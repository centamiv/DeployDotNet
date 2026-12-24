using DeployDotNet.Infrastructure;
using DeployDotNet.Models;

namespace DeployDotNet.Services;

/// <summary>Install / uninstall server-wide services (databases, cache).</summary>
public sealed class ServiceManager(RemoteHost host, SiteRegistry registry)
{
    public static string DisplayName(ServiceKind kind) => kind switch
    {
        ServiceKind.PostgreSql => "PostgreSQL",
        ServiceKind.MariaDb => "MariaDB",
        ServiceKind.SqlServer => "SQL Server",
        ServiceKind.Redis => "Redis",
        _ => kind.ToString(),
    };

    /// <summary>
    /// Versions offered for Ubuntu 26.04 (checked against the vendors' repositories, December 2026).
    /// The first one is the default. A version missing from the Ubuntu archive is installed
    /// from the vendor's official repository by the install script.
    /// </summary>
    public static IReadOnlyList<ServiceVersion> Versions(ServiceKind kind) => kind switch
    {
        ServiceKind.PostgreSql =>
        [
            new("18", "18 — Ubuntu archive, automatic security updates (recommended)"),
            new("19", "19 — official PGDG repository"),
            new("17", "17 — official PGDG repository"),
            new("16", "16 — official PGDG repository"),
            new("15", "15 — official PGDG repository"),
        ],
        ServiceKind.MariaDb =>
        [
            new("11.8", "11.8 LTS — Ubuntu archive, automatic security updates (recommended)"),
            new("12.3", "12.3 LTS — official mariadb.org repository"),
            new("13.1", "13.1 rolling (short-term support) — official mariadb.org repository"),
        ],
        ServiceKind.SqlServer =>
        [
            new("2025", "SQL Server 2025 (17.x) — Microsoft repository (on Ubuntu 26.04: preview channel)"),
        ],
        ServiceKind.Redis =>
        [
            new("ubuntu", "8.0 — Ubuntu archive, automatic security updates (recommended)"),
            new("redis.io", "8.x latest stable — official packages.redis.io repository"),
        ],
        _ => [],
    };

    /// <summary>SQL Server editions (MSSQL_PID). Developer is free but not licensed for production.</summary>
    public static readonly IReadOnlyList<(string Pid, string Label)> SqlServerEditions =
    [
        ("Express", "Express — free, also in production (max 50 GB per database, limited resources)"),
        ("Developer", "Developer — free, full-featured, NOT allowed in production"),
        ("Standard", "Standard — requires a license"),
        ("Enterprise", "Enterprise — requires a license"),
    ];

    private const string RedisConf = "/etc/redis/deploydotnet.conf";

    /// <summary>True if Redis, when full, evicts keys without an expiry too: queued jobs are among them.</summary>
    public async Task<bool> RedisMayEvictJobsAsync(CancellationToken ct = default) =>
        (await host.RunAsync($"grep -q '^maxmemory-policy allkeys' {RedisConf}", sudo: true, stream: false, ct: ct)).Success;

    /// <summary>Lets Redis evict only keys with an expiry, and restarts it.</summary>
    public async Task ProtectRedisQueuesAsync(CancellationToken ct = default)
    {
        var r = await host.RunAsync(
            $"sed -i 's/^maxmemory-policy .*/maxmemory-policy volatile-lru/' {RedisConf} && systemctl restart redis-server", sudo: true, ct: ct);
        if (!r.Success) throw new RemoteCommandException("Updating the Redis configuration failed", r);
    }

    public static DatabaseKind? AsDatabase(ServiceKind kind) => kind switch
    {
        ServiceKind.PostgreSql => DatabaseKind.PostgreSql,
        ServiceKind.MariaDb => DatabaseKind.MariaDb,
        ServiceKind.SqlServer => DatabaseKind.SqlServer,
        _ => null,
    };

    public static string SecretFile(ServiceKind kind) => kind switch
    {
        ServiceKind.SqlServer => $"{RemotePaths.SecretsDir}/sqlserver.env",
        ServiceKind.Redis => $"{RemotePaths.SecretsDir}/redis.env",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), "The service has no saved admin credentials."),
    };

    public async Task<IReadOnlyList<ServiceState>> StatusAsync(CancellationToken ct = default)
    {
        var result = await host.RunScriptAsync(ScriptLibrary.Render("service-status.sh"), stream: false, ct: ct);
        if (!result.Success) throw new RemoteCommandException("Reading the service status failed", result);

        var states = new List<ServiceState>();
        foreach (var line in result.Output.Split('\n', StringSplitOptions.TrimEntries))
        {
            var p = line.Split('|');
            if (p.Length != 5 || !Enum.TryParse<ServiceKind>(p[0], out var kind)) continue;
            states.Add(new ServiceState(kind, p[1] == "1", NullIfEmpty(p[2]), NullIfEmpty(p[3]), NullIfEmpty(p[4])));
        }
        return states;
    }

    public async Task InstallAsync(ServiceKind kind, string version, string? sqlServerEdition = null, int memoryLimitMb = 0, bool redisForQueues = false, CancellationToken ct = default)
    {
        var script = ScriptLibrary.Render("service-install.sh", new Dictionary<string, string?>
        {
            ["SERVICE"] = kind.ToString(),
            ["SVC_VERSION"] = version,
            ["SECRET"] = Shell.GeneratePassword(),
            ["MSSQL_PID"] = sqlServerEdition ?? "Express",
            ["MEMORY_MB"] = memoryLimitMb.ToString(System.Globalization.CultureInfo.InvariantCulture),
            // volatile-lru never evicts keys without an expiry, such as queued jobs.
            ["REDIS_POLICY"] = redisForQueues ? "volatile-lru" : "allkeys-lru",
        }, "apt-sources.sh");
        var result = await host.RunScriptAsync(script, ct: ct);
        if (!result.Success) throw new RemoteCommandException($"Installing {DisplayName(kind)} failed", result);
    }

    public async Task UninstallAsync(ServiceKind kind, bool deleteData, CancellationToken ct = default)
    {
        var users = await SitesUsingAsync(kind, ct);
        if (users.Count > 0)
            throw new InvalidOperationException(
                $"{DisplayName(kind)} is used by: {string.Join(", ", users)}. Remove those sites first.");

        var script = ScriptLibrary.Render("service-uninstall.sh", new Dictionary<string, string?>
        {
            ["SERVICE"] = kind.ToString(),
            ["DELETE_DATA"] = deleteData ? "1" : "0",
        });
        var result = await host.RunScriptAsync(script, ct: ct);
        if (!result.Success) throw new RemoteCommandException($"Uninstalling {DisplayName(kind)} failed", result);
    }

    public async Task<IReadOnlyList<string>> SitesUsingAsync(ServiceKind kind, CancellationToken ct = default) =>
        UsersOf(kind, await registry.ListAsync(ct));

    public Task<IReadOnlyList<SiteDefinition>> ListSitesAsync(CancellationToken ct = default) => registry.ListAsync(ct);

    public static IReadOnlyList<string> UsersOf(ServiceKind kind, IEnumerable<SiteDefinition> sites)
    {
        var db = AsDatabase(kind);
        return sites
            .Where(s => db is not null ? s.Database == db : kind == ServiceKind.Redis && s.UseRedis)
            .Select(s => s.Name)
            .ToList();
    }

    /// <summary>Reads one value of a service's admin secret file (root-only on the server).</summary>
    public async Task<string?> ReadSecretAsync(ServiceKind kind, string key, CancellationToken ct = default)
    {
        var content = await host.ReadFileAsync(SecretFile(kind), sudo: true, ct: ct);
        return EnvFile.Parse(content).TryGetValue(key, out var value) ? value : null;
    }

    /// <summary>Total RAM of the server in MB (for memory limit defaults).</summary>
    public async Task<int> TotalMemoryMbAsync(CancellationToken ct = default)
    {
        var r = await host.RunAsync("awk '/MemTotal/{print int($2/1024)}' /proc/meminfo", stream: false, ct: ct);
        return int.TryParse(r.Output.Trim(), out var mb) ? mb : 0;
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
