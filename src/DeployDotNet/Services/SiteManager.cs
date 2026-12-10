using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Templates;

namespace DeployDotNet.Services;

/// <summary>Add / update / remove sites on the server.</summary>
public sealed class SiteManager(RemoteHost host, SiteRegistry registry)
{
    public const string ConnectionStringKey = "ConnectionStrings__DefaultConnection";

    // ------------------------------------------------------------------ add

    public async Task CreateAsync(SiteDefinition site, CancellationToken ct = default)
    {
        if (await registry.GetAsync(site.Name, ct) is not null)
            throw new InvalidOperationException($"Il sito {site.Name} esiste già.");

        var env = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (site.Database != DatabaseKind.None)
        {
            env[ConnectionStringKey] = await CreateDatabaseAsync(site, ct);
        }

        await RunOrThrow("site-create.sh", "Creazione del sito fallita", ct, new()
        {
            ["SITE_NAME"] = site.Name,
            ["SITE_USER"] = site.SystemUser,
            ["SITE_ROOT"] = site.Root,
            ["SITE_HOME"] = site.HomePath,
            ["REPO_URL"] = site.RepositoryUrl,
            ["BRANCH"] = site.Branch,
            ["ENV_FILE"] = site.EnvFilePath,
        });
        await WriteEnvAsync(site, env, ct);

        // Saved early so a failed first deploy can still be updated or removed from the menu.
        await registry.SaveAsync(site, ct);

        await DeployAsync(site, ct);
        await ApplyNginxAsync(site, ct);

        if (site.EnableHttps)
        {
            await IssueCertificateAsync(site, ct);
        }
    }

    private async Task<string> CreateDatabaseAsync(SiteDefinition site, CancellationToken ct)
    {
        var password = Shell.GeneratePassword();
        await RunOrThrow("db-create.sh", "Creazione del database fallita", ct, new()
        {
            ["DB_KIND"] = site.Database.ToString(),
            ["DB_NAME"] = site.DatabaseName,
            ["DB_USER"] = site.DatabaseUser,
            ["DB_PASSWORD"] = password,
        });
        return site.Database switch
        {
            DatabaseKind.PostgreSql => $"Host=localhost;Database={site.DatabaseName};Username={site.DatabaseUser};Password={password}",
            DatabaseKind.MariaDb => $"Server=localhost;Database={site.DatabaseName};User={site.DatabaseUser};Password={password}",
            _ => throw new ArgumentOutOfRangeException(nameof(site)),
        };
    }

    // --------------------------------------------------------------- update

    /// <summary>Pull, publish into a new release, then switch over with health check and auto-rollback.</summary>
    public async Task DeployAsync(SiteDefinition site, CancellationToken ct = default)
    {
        var build = await RunOrThrow("site-build.sh", "Build fallita", ct, new()
        {
            ["SITE_ROOT"] = site.Root,
            ["SITE_USER"] = site.SystemUser,
            ["BRANCH"] = site.Branch,
            ["PROJECT_PATH"] = site.ProjectPath,
            ["DOTNET_CHANNEL"] = site.DotnetChannel,
        });

        var release = ReadMarker(build.Output, "DD_RELEASE") ?? throw new InvalidOperationException("Release non riportata dallo script di build.");
        var entry = ReadMarker(build.Output, "DD_ENTRY") ?? throw new InvalidOperationException("Entry assembly non riportato dallo script di build.");

        if (site.EntryAssembly != entry || await host.ReadFileAsync(site.UnitFilePath, ct: ct) is null)
        {
            site.EntryAssembly = entry;
            await ApplyUnitAsync(site, ct);
        }

        await ActivateAsync(site, release, discardOnFailure: true, ct);
        site.LastDeployedAt = DateTimeOffset.UtcNow;
        await registry.SaveAsync(site, ct);
    }

    public async Task ActivateAsync(SiteDefinition site, string release, bool discardOnFailure = false, CancellationToken ct = default)
    {
        await RunOrThrow("site-activate.sh", "Attivazione release fallita", ct, new()
        {
            ["SITE_ROOT"] = site.Root,
            ["SERVICE"] = site.ServiceName,
            ["RELEASE"] = release,
            ["PORT"] = site.InternalPort.ToString(),
            ["HEALTH_PATH"] = site.HealthCheckPath,
            ["KEEP_RELEASES"] = site.KeepReleases.ToString(),
            ["DISCARD_ON_FAILURE"] = discardOnFailure ? "1" : "0",
        });
        site.CurrentRelease = release;
        await registry.SaveAsync(site, ct);
    }

    public async Task<IReadOnlyList<string>> ListReleasesAsync(SiteDefinition site, CancellationToken ct = default)
    {
        var result = await host.RunAsync($"ls -1 {Shell.Quote(site.Root + "/releases")} | sort -r", stream: false, ct: ct);
        return result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public async Task ApplyUnitAsync(SiteDefinition site, CancellationToken ct = default)
    {
        await host.WriteFileAsync(site.UnitFilePath, SystemdUnitTemplate.Render(site), ct: ct);
        await SudoOrThrow($"systemctl daemon-reload && systemctl enable {site.ServiceName}", "systemd", ct);
    }

    public async Task ApplyNginxAsync(SiteDefinition site, CancellationToken ct = default)
    {
        await host.WriteFileAsync(site.NginxConfPath, NginxSiteTemplate.Render(site), ct: ct);
        await SudoOrThrow(
            $"ln -sfn {Shell.Quote(site.NginxConfPath)} {Shell.Quote(site.NginxEnabledPath)} && nginx -t && systemctl reload nginx",
            "Configurazione nginx non valida", ct);
    }

    /// <summary>
    /// certbot only obtains the certificate (nginx authenticator); the TLS server block is
    /// written by our template so nginx config stays fully managed by this tool.
    /// </summary>
    public async Task IssueCertificateAsync(SiteDefinition site, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(site.LetsEncryptEmail))
            throw new InvalidOperationException("Email Let's Encrypt mancante.");

        var domains = string.Join(' ', site.Domains.Select(d => "-d " + Shell.Quote(d)));
        await SudoOrThrow(
            $"certbot certonly --nginx --non-interactive --agree-tos -m {Shell.Quote(site.LetsEncryptEmail)} " +
            $"--cert-name {Shell.Quote(site.Name)} {domains} --deploy-hook 'systemctl reload nginx'",
            "Emissione certificato fallita", ct);

        site.HttpsCertificateIssued = true;
        await ApplyNginxAsync(site, ct);
        if (site.EntryAssembly is not null)
        {
            await ApplyUnitAsync(site, ct); // adds ASPNETCORE_HTTPS_PORT
            await RestartAsync(site, ct);
        }
        await registry.SaveAsync(site, ct);
    }

    public Task RestartAsync(SiteDefinition site, CancellationToken ct = default) =>
        SudoOrThrow($"systemctl restart {site.ServiceName}", "Riavvio fallito", ct);

    public async Task<string> StatusAsync(SiteDefinition site, int logLines = 50, CancellationToken ct = default)
    {
        var r = await host.RunAsync(
            $"systemctl status {site.ServiceName} --no-pager -n 0; echo; journalctl -u {site.ServiceName} -n {logLines} --no-pager",
            sudo: true, stream: false, ct: ct);
        return r.Output;
    }

    public async Task<SortedDictionary<string, string>> ReadEnvAsync(SiteDefinition site, CancellationToken ct = default) =>
        EnvFile.Parse(await host.ReadFileAsync(site.EnvFilePath, sudo: true, ct: ct));

    public Task WriteEnvAsync(SiteDefinition site, IReadOnlyDictionary<string, string> values, CancellationToken ct = default) =>
        host.WriteFileAsync(site.EnvFilePath, EnvFile.Serialize(values), "0600", "root:root", ct);

    // --------------------------------------------------------------- remove

    public async Task RemoveAsync(SiteDefinition site, bool dropDatabase, bool deleteCertificate, CancellationToken ct = default)
    {
        await RunOrThrow("site-remove.sh", "Rimozione del sito fallita", ct, new()
        {
            ["SITE_NAME"] = site.Name,
            ["SITE_USER"] = site.SystemUser,
            ["SITE_ROOT"] = site.Root,
            ["SITE_HOME"] = site.HomePath,
            ["SERVICE"] = site.ServiceName,
            ["UNIT_FILE"] = site.UnitFilePath,
            ["NGINX_CONF"] = site.NginxConfPath,
            ["NGINX_ENABLED"] = site.NginxEnabledPath,
            ["ENV_FILE"] = site.EnvFilePath,
            ["MANIFEST"] = site.ManifestPath,
            ["DELETE_CERT"] = deleteCertificate ? "1" : "0",
        });

        if (dropDatabase && site.Database != DatabaseKind.None)
        {
            await RunOrThrow("db-drop.sh", "Rimozione del database fallita", ct, new()
            {
                ["DB_KIND"] = site.Database.ToString(),
                ["DB_NAME"] = site.DatabaseName,
                ["DB_USER"] = site.DatabaseUser,
            });
        }
    }

    // -------------------------------------------------------------- helpers

    private async Task<CommandResult> RunOrThrow(string script, string error, CancellationToken ct, Dictionary<string, string?> vars)
    {
        var result = await host.RunScriptAsync(ScriptLibrary.Render(script, vars), ct: ct);
        if (!result.Success) throw new RemoteCommandException(error, result);
        return result;
    }

    private async Task SudoOrThrow(string command, string error, CancellationToken ct)
    {
        var result = await host.RunAsync(command, sudo: true, ct: ct);
        if (!result.Success) throw new RemoteCommandException(error, result);
    }

    private static string? ReadMarker(string output, string key) =>
        output.Split('\n')
            .Select(l => l.Trim())
            .LastOrDefault(l => l.StartsWith(key + "=", StringComparison.Ordinal))?[(key.Length + 1)..];
}
