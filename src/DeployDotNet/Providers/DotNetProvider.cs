using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Templates;

namespace DeployDotNet.Providers;

/// <summary>ASP.NET Core / Blazor: <c>dotnet publish</c>, Kestrel behind nginx.</summary>
public sealed class DotNetProvider : ISiteProvider
{
    public const string ConnectionStringKey = "ConnectionStrings__DefaultConnection";
    public const string RedisConnectionStringKey = "ConnectionStrings__Redis";

    private static readonly HashSet<string> ManagedKeys = new(StringComparer.Ordinal) { ConnectionStringKey, RedisConnectionStringKey };

    public SiteKind Kind => SiteKind.DotNet;
    public string DisplayName => ".NET (ASP.NET Core / Blazor)";
    public string Describe(SiteDefinition site) => $".NET {site.DotnetChannel}";

    public IReadOnlyList<RuntimeVersion> RuntimeVersions { get; } =
    [
        new("10.0", ".NET SDK 10.0"),
        new("11.0", ".NET SDK 11.0"),
    ];

    public bool SideBySideRuntimes => true;

    public string InstalledRuntimesCommand =>
        "dotnet --list-sdks 2>/dev/null | awk '{print $1}' | cut -d. -f1,2 | sort -u";

    public string StatusCommand => """
        echo ".NET SDK:"; (dotnet --list-sdks 2>/dev/null || echo 'not installed') | sed 's/^/  /'
        if [ -x /opt/deploydotnet/dotnet/dotnet ]; then
          echo ".NET SDK for global.json (build only):"; /opt/deploydotnet/dotnet/dotnet --list-sdks 2>/dev/null | sed 's/^/  /'
        fi
        """;

    public ScriptCall ProvisionScript(IReadOnlyList<string> versions) =>
        new("provision-dotnet.sh", new Dictionary<string, string?> { ["DOTNET_CHANNELS"] = string.Join(' ', versions) });

    public string? MissingRuntime(SiteDefinition site, IReadOnlyCollection<string> installed) =>
        installed.Contains(site.DotnetChannel) ? null : site.DotnetChannel;

    public IEnumerable<string> Validate(SiteDefinition s)
    {
        if (!IsValidProjectPath(s.ProjectPath ?? "")) yield return "invalid .csproj path";
        if (RuntimeVersions.All(v => v.Id != s.DotnetChannel)) yield return $".NET {s.DotnetChannel} not supported";
        if (!Shell.WordRegex().IsMatch(s.AspNetCoreEnvironment ?? "")) yield return "invalid ASPNETCORE_ENVIRONMENT";
    }

    public static bool IsValidProjectPath(string v) =>
        v.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
        && Path.GetFileName(v).Length > ".csproj".Length
        && !v.StartsWith('/') && !v.Contains("..") && !v.Contains('\\');

    public void CopySettings(SiteDefinition from, SiteDefinition to)
    {
        to.DotnetChannel = from.DotnetChannel;
        to.AspNetCoreEnvironment = from.AspNetCoreEnvironment;
    }

    public bool CanRun(SiteDefinition site) => site.EntryAssembly is not null;

    public IReadOnlySet<string> ManagedEnvKeys(SiteDefinition site) => ManagedKeys;

    public IReadOnlyList<string> SharedSecretKeys => [];

    public IReadOnlyDictionary<string, string> DatabaseEnvironment(SiteDefinition site, string password) => new Dictionary<string, string>
    {
        [ConnectionStringKey] = site.Database switch
        {
            DatabaseKind.PostgreSql => $"Host=localhost;Database={site.DatabaseName};Username={site.DatabaseUser};Password={password}",
            DatabaseKind.MariaDb => $"Server=localhost;Database={site.DatabaseName};User={site.DatabaseUser};Password={password}",
            // Encrypted by default (Microsoft.Data.SqlClient): the local server has a self-signed certificate.
            // 127.0.0.1, not localhost: SQL Server listens on IPv4 loopback only and clients may try ::1 first.
            DatabaseKind.SqlServer => $"Server=127.0.0.1,1433;Database={site.DatabaseName};User Id={site.DatabaseUser};Password={password};TrustServerCertificate=True",
            _ => throw new ArgumentOutOfRangeException(nameof(site)),
        },
    };

    public IReadOnlyDictionary<string, string> RedisEnvironment(string password) =>
        new Dictionary<string, string> { [RedisConnectionStringKey] = $"localhost:6379,password={password}" };

    public bool EnsureSecrets(SiteDefinition site, IDictionary<string, string> environment) => false;

    public IReadOnlyList<string> BuiltInPersistentFolders => [];

    public ScriptCall BuildScript(SiteDefinition site, IReadOnlyDictionary<string, string> environment) =>
        new("site-build-dotnet.sh", new Dictionary<string, string?>
        {
            ["SITE_ROOT"] = site.Root,
            ["SITE_USER"] = site.SystemUser,
            ["BRANCH"] = site.Branch,
            ["PROJECT_PATH"] = site.ProjectPath,
            ["DOTNET_CHANNEL"] = site.DotnetChannel,
            ["PERSISTENT_FOLDERS"] = string.Join(' ', site.PersistentFolders),
        }, "release-common.sh");

    public bool ApplyBuildResult(SiteDefinition site, Func<string, string?> marker)
    {
        var entry = marker("DD_ENTRY") ?? throw new InvalidOperationException("The build script did not report the entry assembly.");
        var changed = site.EntryAssembly != entry;
        site.EntryAssembly = entry;
        return changed;
    }

    // The app chooses its own keys: there is nothing the tool can tell apart.
    public IReadOnlyList<string> RedisKeyPrefixes(SiteDefinition site) => [];

    public AddressUse AddressUse(SiteDefinition site) => Providers.AddressUse.None;

    public ScriptCall? ReleaseHook(SiteDefinition site, bool migrate) => null;

    public IReadOnlyList<UnitFile> Units(SiteDefinition site)
    {
        var name = site.ServiceName + ".service";
        return [new UnitFile(name, DotNetUnitTemplate.Render(site), [name])];
    }

    public IReadOnlyList<ConfigFile> ConfigFiles(SiteDefinition site) => [];

    public string NginxServerBody(SiteDefinition site) => $$"""
            # Kestrel default MaxRequestBodySize is 30 MB
            client_max_body_size {{UploadLimit.RequestMb(site)}}m;

            location / {
                proxy_pass         http://127.0.0.1:{{site.InternalPort}};
                proxy_http_version 1.1;
                proxy_set_header   Upgrade $http_upgrade;
                proxy_set_header   Connection $connection_upgrade;
                proxy_set_header   Host $host;
                proxy_cache_bypass $http_upgrade;
                proxy_set_header   X-Forwarded-For $proxy_add_x_forwarded_for;
                proxy_set_header   X-Forwarded-Proto $scheme;
                proxy_set_header   X-Forwarded-Host $host;
                # Blazor Server / SignalR: long-lived connections, no buffering
                proxy_buffering    off;
                proxy_read_timeout 100s;
            }
        """;
}
