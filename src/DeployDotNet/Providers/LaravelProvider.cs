using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Templates;

namespace DeployDotNet.Providers;

/// <summary>
/// Laravel on FrankenPHP: Composer and asset build, the web server as a systemd service and one more
/// service for each long-running process (queues, scheduler, Horizon, Reverb...).
/// </summary>
public sealed class LaravelProvider : ISiteProvider
{
    public SiteKind Kind => SiteKind.Laravel;
    public string DisplayName => "Laravel PHP (v13, on FrankenPHP)";

    public string Describe(SiteDefinition site)
    {
        var o = LaravelEnvironment.Options(site);
        return $"Laravel {o.FrameworkVersion}".TrimEnd() + (o.Server == LaravelServer.Octane ? " (Octane)" : "");
    }

    public IReadOnlyList<RuntimeVersion> RuntimeVersions { get; } =
    [
        new("8.5", "PHP 8.5 with FrankenPHP, Composer and Node.js (recommended)"),
        new("8.4", "PHP 8.4 with FrankenPHP, Composer and Node.js"),
        new("8.3", "PHP 8.3 with FrankenPHP, Composer and Node.js (minimum for Laravel PHP v13)"),
    ];

    // The official packages have the same names for every PHP version.
    public bool SideBySideRuntimes => false;

    public string InstalledRuntimesCommand => """
        if [ -x /usr/bin/frankenphp ] && [ -x /usr/bin/php-zts ] && [ -f /usr/local/bin/composer ] && command -v npm >/dev/null; then
          /usr/bin/php-zts -r 'echo PHP_MAJOR_VERSION.".".PHP_MINOR_VERSION."\n";'
        fi
        """;

    public string StatusCommand => """
        if [ -x /usr/bin/php-zts ]; then
          echo "PHP:     $(/usr/bin/php-zts -r 'echo PHP_VERSION;')"
          echo "FrankenPHP: $(dpkg-query -W -f='${Version}' frankenphp 2>/dev/null | sed 's/+.*//')"
          echo "Node.js: $(node --version 2>/dev/null || echo 'not installed')"
        else
          echo "PHP:     not installed"
        fi
        """;

    public ScriptCall ProvisionScript(IReadOnlyList<string> versions) =>
        new("provision-laravel.sh", new Dictionary<string, string?> { ["PHP_VERSION"] = versions.Single() }, "apt-sources.sh");

    // One PHP per server: whether the app accepts it is checked by Composer at build time.
    public string? MissingRuntime(SiteDefinition site, IReadOnlyCollection<string> installed) =>
        installed.Count > 0 ? null : RuntimeVersions[0].Id;

    // ------------------------------------------------------------ manifest

    public IEnumerable<string> Validate(SiteDefinition s)
    {
        if (!IsValidAppPath(s.ProjectPath ?? "")) yield return "invalid application folder";
        if (s.Laravel is not { } o) { yield return "Laravel settings missing"; yield break; }

        if (!Shell.WordRegex().IsMatch(o.AppEnvironment ?? "")) yield return "invalid APP_ENV";
        if (!Enum.IsDefined(o.Server)) yield return "invalid server mode";
        if (o.OctaneWorkers is < 0 or > 512) yield return "invalid number of Octane workers (0-512)";
        if (o.OctaneMaxRequests is < 1 or > 1_000_000) yield return "invalid number of requests per Octane worker";
        if (PersistentFolder.Clash(BuiltInPersistentFolders, s.PersistentFolders ?? []))
            yield return "storage is always persistent: remove it from the persistent folders";

        foreach (var q in o.QueueWorkers ?? [])
        {
            if (!LaravelOptions.ProcessNameRegex().IsMatch(q.Name ?? "")) yield return $"invalid queue worker name '{q.Name}'";
            if (q.Connection is not null && !LaravelOptions.ConnectionRegex().IsMatch(q.Connection)) yield return $"{q.Name}: invalid queue connection";
            if (!LaravelOptions.QueueNamesRegex().IsMatch(q.Queues ?? "")) yield return $"{q.Name}: invalid queue names";
            if (q.Processes is < 1 or > 64) yield return $"{q.Name}: invalid number of processes (1-64)";
            if (q.Tries is < 0 or > 1000) yield return $"{q.Name}: invalid number of tries (0-1000)";
            if (q.Timeout is < 1 or > 86_400) yield return $"{q.Name}: invalid timeout (1-86400 seconds)";
            if (q.MemoryMb is < 32 or > 65_536) yield return $"{q.Name}: invalid memory limit (32-65536 MB)";
        }
        foreach (var p in o.CustomProcesses ?? [])
        {
            if (!LaravelOptions.ProcessNameRegex().IsMatch(p.Name ?? "")) yield return $"invalid process name '{p.Name}'";
            if (!LaravelOptions.ArtisanCommandRegex().IsMatch(p.Command ?? "")) yield return $"{p.Name}: invalid artisan command";
            if (p.Processes is < 1 or > 64) yield return $"{p.Name}: invalid number of processes (1-64)";
        }
        if ((o.QueueWorkers ?? []).GroupBy(q => q.Name).Any(g => g.Count() > 1)) yield return "queue worker names must be unique";
        if ((o.CustomProcesses ?? []).GroupBy(p => p.Name).Any(g => g.Count() > 1)) yield return "process names must be unique";
    }

    /// <summary>"." or a relative folder without '..'.</summary>
    public static bool IsValidAppPath(string v) => v == "." || PersistentFolder.IsValid(v);

    public void CopySettings(SiteDefinition from, SiteDefinition to)
    {
        var o = LaravelEnvironment.Options(from);
        to.Laravel = new LaravelOptions
        {
            AppEnvironment = o.AppEnvironment,
            Server = o.Server,
            OctaneWorkers = o.OctaneWorkers,
            OctaneMaxRequests = o.OctaneMaxRequests,
            RunMigrations = o.RunMigrations,
            DevPackages = o.DevPackages,
            Scheduler = o.Scheduler,
            QueueWorkers = [.. o.QueueWorkers ?? []],
            Horizon = o.Horizon,
            Reverb = o.Reverb,
            InertiaSsr = o.InertiaSsr,
            Pulse = o.Pulse,
            PulseRedisIngest = o.PulseRedisIngest,
            Nightwatch = o.Nightwatch,
            CustomProcesses = [.. o.CustomProcesses ?? []],
        };
    }

    public bool CanRun(SiteDefinition site) => site.CurrentRelease is not null;

    // --------------------------------------------------------- environment

    private static readonly string[] DatabaseKeys = ["DB_CONNECTION", "DB_HOST", "DB_PORT", "DB_DATABASE", "DB_USERNAME", "DB_PASSWORD"];
    private static readonly string[] RedisKeys = ["REDIS_HOST", "REDIS_PORT", "REDIS_PASSWORD"];

    /// <summary>
    /// Only the credentials of the services the tool manages: a site with an external database keeps its
    /// DB_* variables in exports.
    /// </summary>
    public IReadOnlySet<string> ManagedEnvKeys(SiteDefinition site) => new HashSet<string>(
        (site.Database != DatabaseKind.None ? DatabaseKeys : []).Concat(site.UseRedis ? RedisKeys : []), StringComparer.Ordinal);

    // Encrypted columns and signed links
    public IReadOnlyList<string> SharedSecretKeys { get; } = ["APP_KEY", "APP_PREVIOUS_KEYS"];

    public IReadOnlyDictionary<string, string> DatabaseEnvironment(SiteDefinition site, string password)
    {
        var (connection, port) = site.Database switch
        {
            DatabaseKind.PostgreSql => ("pgsql", "5432"),
            DatabaseKind.MariaDb => ("mariadb", "3306"),
            DatabaseKind.SqlServer => ("sqlsrv", "1433"),
            _ => throw new ArgumentOutOfRangeException(nameof(site)),
        };
        var env = new Dictionary<string, string>
        {
            ["DB_CONNECTION"] = connection,
            // An address, not localhost: PDO would look for a MySQL socket in PHP's default location.
            ["DB_HOST"] = "127.0.0.1",
            ["DB_PORT"] = port,
            ["DB_DATABASE"] = site.DatabaseName!,
            ["DB_USERNAME"] = site.DatabaseUser!,
            ["DB_PASSWORD"] = password,
        };
        if (site.Database == DatabaseKind.SqlServer)
        {
            // Self-signed certificate. Read by the two lines Laravel ships commented out in config/database.php.
            env["DB_ENCRYPT"] = "yes";
            env["DB_TRUST_SERVER_CERTIFICATE"] = "true";
        }
        return env;
    }

    public IReadOnlyDictionary<string, string> RedisEnvironment(string password) => new Dictionary<string, string>
    {
        ["REDIS_HOST"] = "127.0.0.1",
        ["REDIS_PORT"] = "6379",
        ["REDIS_PASSWORD"] = password,
    };

    public bool EnsureSecrets(SiteDefinition site, IDictionary<string, string> environment) =>
        LaravelEnvironment.EnsureSecrets(site, environment);

    // ------------------------------------------------------------- release

    public IReadOnlyList<string> BuiltInPersistentFolders { get; } = ["storage"];

    public ScriptCall BuildScript(SiteDefinition site, IReadOnlyDictionary<string, string> environment)
    {
        var o = LaravelEnvironment.Options(site);
        return new("site-build-laravel.sh", new Dictionary<string, string?>
        {
            ["SITE_ROOT"] = site.Root,
            ["SITE_USER"] = site.SystemUser,
            ["BRANCH"] = site.Branch,
            ["PROJECT_PATH"] = site.ProjectPath,
            ["PERSISTENT_FOLDERS"] = string.Join(' ', BuiltInPersistentFolders.Concat(site.PersistentFolders)),
            ["REQUIRED_PACKAGES"] = string.Join(' ', RequiredPackages(o)),
            ["DEV_PACKAGES"] = o.DevPackages ? "1" : "0",
            ["BUILD_SSR"] = o.InertiaSsr ? "1" : "0",
            ["BUILD_VARIABLES"] = string.Join('\n', LaravelEnvironment.BuildVariables(site, environment).Select(v => $"{v.Key}={v.Value}")),
            ["COMPOSER_CREDENTIALS"] = environment.GetValueOrDefault("COMPOSER_AUTH"),
            ["SHARES_WITH_PATH"] = site.SharesWithPath ?? "",
            ["SQLITE_FILE"] = site.Database == DatabaseKind.None ? LaravelEnvironment.SqlitePath(site) : "",
        }, "release-common.sh");
    }

    /// <summary>Composer packages the enabled features need: a deploy without them stops before going live.</summary>
    public static IEnumerable<string> RequiredPackages(LaravelOptions o)
    {
        if (o.Server == LaravelServer.Octane) yield return "laravel/octane";
        if (o.Horizon) yield return "laravel/horizon";
        if (o.Reverb) yield return "laravel/reverb";
        if (o.Pulse) yield return "laravel/pulse";
        if (o.Nightwatch) yield return "laravel/nightwatch";
        if (o.InertiaSsr) yield return "inertiajs/inertia-laravel";
    }

    public bool ApplyBuildResult(SiteDefinition site, Func<string, string?> marker)
    {
        LaravelEnvironment.Options(site).FrameworkVersion = marker("DD_FRAMEWORK");
        // Always: the release hook reads the defaults file, which must match the manifest.
        return true;
    }

    // APP_URL, plus the WebSocket address compiled into the assets
    public IReadOnlyList<string> RedisKeyPrefixes(SiteDefinition site) =>
        site.UseRedis ? [LaravelEnvironment.RedisPrefix(site), LaravelEnvironment.HorizonPrefix(site)] : [];

    public AddressUse AddressUse(SiteDefinition site) =>
        LaravelEnvironment.Options(site).Reverb ? Providers.AddressUse.Build : Providers.AddressUse.Environment;

    public ScriptCall? ReleaseHook(SiteDefinition site, bool migrate) =>
        new("laravel-runtime.sh", new Dictionary<string, string?>
        {
            ["SITE_USER"] = site.SystemUser,
            ["SITE_HOME"] = site.HomePath,
            ["SHARED_PATH"] = site.SharedPath,
            ["SHARES_WITH_PATH"] = site.SharesWithPath ?? "",
            ["ENV_DEFAULTS"] = site.DefaultsFilePath,
            ["ENV_SECRETS"] = site.EnvFilePath,
            ["MIGRATE"] = migrate && LaravelEnvironment.Options(site).RunMigrations ? "1" : "0",
        });

    // ------------------------------------------------------------ services

    public IReadOnlyList<UnitFile> Units(SiteDefinition site) => LaravelUnitTemplates.Render(site);

    public IReadOnlyList<ConfigFile> ConfigFiles(SiteDefinition site)
    {
        var files = new List<ConfigFile> { new(site.DefaultsFilePath, EnvFile.Serialize(LaravelEnvironment.Defaults(site)), "0600") };
        if (site.MaxUploadMb > 0)
        {
            files.Add(new(site.PhpIniPath,
                "; Managed by DeployDotNet - do not edit by hand, changes will be overwritten.\n" +
                $"upload_max_filesize = {site.MaxUploadMb}M\npost_max_size = {UploadLimit.RequestMb(site)}M\n"));
        }
        // In Octane mode the Caddyfile comes with the release: see site-build-laravel.sh.
        if (LaravelEnvironment.Options(site).Server == LaravelServer.Classic)
            files.Add(new(site.CaddyfilePath, CaddyfileTemplate.Render(site)));
        return files;
    }

    public string NginxServerBody(SiteDefinition site)
    {
        var o = LaravelEnvironment.Options(site);
        var body = $$"""
                # Same limit as PHP's post_max_size: see the site's settings
                client_max_body_size {{UploadLimit.RequestMb(site)}}m;

                proxy_http_version 1.1;
                proxy_set_header   Host $host;
                proxy_set_header   Upgrade $http_upgrade;
                proxy_set_header   Connection $connection_upgrade;
                proxy_set_header   X-Forwarded-For $proxy_add_x_forwarded_for;
                proxy_set_header   X-Forwarded-Proto $scheme;
                proxy_set_header   X-Forwarded-Host $host;
                # Laravel trusts these too: never let a client set them
                proxy_set_header   X-Forwarded-Port $server_port;
                proxy_set_header   X-Forwarded-Prefix "";
                proxy_buffer_size  16k;
                proxy_buffers      8 16k;
                proxy_busy_buffers_size 32k;
                proxy_read_timeout 100s;

                # Only index.php runs: an uploaded .php file under /storage must not
                location ~* ^/(?!index\.php(/|$)).*\.php(/|$) { return 404; }
                location ~ /\.(?!well-known(/|$)) { return 404; }

                location / {
                    proxy_pass http://127.0.0.1:{{site.InternalPort}};
                }
            """;

        if (o.Server == LaravelServer.Octane)
        {
            body += "\n\n" + $$"""
                    # Mercure hub built into FrankenPHP (server-sent events)
                    location = /.well-known/mercure {
                        proxy_pass         http://127.0.0.1:{{site.InternalPort}};
                        proxy_buffering    off;
                        proxy_read_timeout 24h;
                    }
                """;
        }

        if (o.Reverb)
        {
            body += "\n\n" + $$"""
                    # Reverb: WebSocket connections to /app/<key>. Anything else under /app is the application's.
                    location ~ ^/app/[^/]+$ {
                        set $dd_backend 127.0.0.1:{{site.InternalPort}};
                        if ($http_upgrade ~* ^websocket$) {
                            set $dd_backend 127.0.0.1:{{o.ReverbPort}};
                            set $dd_access off;   # not every browser sends the site's password with a WebSocket
                        }
                        proxy_pass         http://$dd_backend;
                        proxy_read_timeout 1h;
                        proxy_send_timeout 1h;
                    }

                    # Reverb's HTTP API: the app publishes events here. Every request is signed with the app secret.
                    location ~ ^/apps/[^/]+/(events|batch_events|connections|channels|users)(/|$) {
                        set $dd_access off;
                        proxy_pass http://127.0.0.1:{{o.ReverbPort}};
                    }
                """;
        }
        return body;
    }
}
