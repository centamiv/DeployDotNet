using DeployDotNet.Infrastructure;
using DeployDotNet.Models;

namespace DeployDotNet.Services;

/// <summary>Install / uninstall server-wide services (databases, cache).</summary>
public sealed class ServiceManager(RemoteHost host, SiteRegistry registry)
{
    public const string RedisConnectionStringKey = "ConnectionStrings__Redis";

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
            new("18", "18 — archivio Ubuntu, aggiornamenti di sicurezza automatici (consigliata)"),
            new("19", "19 — repository ufficiale PGDG"),
            new("17", "17 — repository ufficiale PGDG"),
            new("16", "16 — repository ufficiale PGDG"),
            new("15", "15 — repository ufficiale PGDG"),
        ],
        ServiceKind.MariaDb =>
        [
            new("11.8", "11.8 LTS — archivio Ubuntu, aggiornamenti di sicurezza automatici (consigliata)"),
            new("12.3", "12.3 LTS — repository ufficiale mariadb.org"),
            new("13.1", "13.1 rolling (supporto breve) — repository ufficiale mariadb.org"),
        ],
        ServiceKind.SqlServer =>
        [
            new("2025", "SQL Server 2025 (17.x) — repository Microsoft (su Ubuntu 26.04: canale preview)"),
        ],
        ServiceKind.Redis =>
        [
            new("ubuntu", "8.0 — archivio Ubuntu, aggiornamenti di sicurezza automatici (consigliata)"),
            new("redis.io", "8.x ultima stabile — repository ufficiale packages.redis.io"),
        ],
        _ => [],
    };

    /// <summary>SQL Server editions (MSSQL_PID). Developer is free but not licensed for production.</summary>
    public static readonly IReadOnlyList<(string Pid, string Label)> SqlServerEditions =
    [
        ("Express", "Express — gratuita anche in produzione (max 50 GB per database, risorse limitate)"),
        ("Developer", "Developer — gratuita, completa, NON utilizzabile in produzione"),
        ("Standard", "Standard — richiede una licenza"),
        ("Enterprise", "Enterprise — richiede una licenza"),
    ];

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
        _ => throw new ArgumentOutOfRangeException(nameof(kind), "Il servizio non ha credenziali amministrative salvate."),
    };

    public async Task<IReadOnlyList<ServiceState>> StatusAsync(CancellationToken ct = default)
    {
        var result = await host.RunScriptAsync(ScriptLibrary.Render("service-status.sh"), stream: false, ct: ct);
        if (!result.Success) throw new RemoteCommandException("Lettura dello stato dei servizi fallita", result);

        var states = new List<ServiceState>();
        foreach (var line in result.Output.Split('\n', StringSplitOptions.TrimEntries))
        {
            var p = line.Split('|');
            if (p.Length != 5 || !Enum.TryParse<ServiceKind>(p[0], out var kind)) continue;
            states.Add(new ServiceState(kind, p[1] == "1", NullIfEmpty(p[2]), NullIfEmpty(p[3]), NullIfEmpty(p[4])));
        }
        return states;
    }

    public async Task InstallAsync(ServiceKind kind, string version, string? sqlServerEdition = null, int memoryLimitMb = 0, CancellationToken ct = default)
    {
        var script = ScriptLibrary.Render("service-install.sh", new Dictionary<string, string?>
        {
            ["SERVICE"] = kind.ToString(),
            ["SVC_VERSION"] = version,
            ["SECRET"] = Shell.GeneratePassword(),
            ["MSSQL_PID"] = sqlServerEdition ?? "Express",
            ["MEMORY_MB"] = memoryLimitMb.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });
        var result = await host.RunScriptAsync(script, ct: ct);
        if (!result.Success) throw new RemoteCommandException($"Installazione di {DisplayName(kind)} fallita", result);
    }

    public async Task UninstallAsync(ServiceKind kind, bool deleteData, CancellationToken ct = default)
    {
        var users = await SitesUsingAsync(kind, ct);
        if (users.Count > 0)
            throw new InvalidOperationException(
                $"{DisplayName(kind)} è usato da: {string.Join(", ", users)}. Rimuovi prima quei siti.");

        var script = ScriptLibrary.Render("service-uninstall.sh", new Dictionary<string, string?>
        {
            ["SERVICE"] = kind.ToString(),
            ["DELETE_DATA"] = deleteData ? "1" : "0",
        });
        var result = await host.RunScriptAsync(script, ct: ct);
        if (!result.Success) throw new RemoteCommandException($"Disinstallazione di {DisplayName(kind)} fallita", result);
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
