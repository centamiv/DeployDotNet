using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Templates;

namespace DeployDotNet.Services;

/// <summary>Add / update / remove sites on the server.</summary>
public sealed class SiteManager(RemoteHost host, SiteRegistry registry)
{
    public const string ConnectionStringKey = "ConnectionStrings__DefaultConnection";

    public RemoteHost Host => host;

    // ------------------------------------------------------------------ add

    /// <param name="environment">Variables to start with (from an export); the managed connection strings win.</param>
    public async Task CreateAsync(SiteDefinition site, IReadOnlyDictionary<string, string>? environment = null, CancellationToken ct = default)
    {
        if (await registry.GetAsync(site.Name, ct) is not null)
            throw new InvalidOperationException($"The site {site.Name} already exists.");

        var env = environment is null
            ? new SortedDictionary<string, string>(StringComparer.Ordinal)
            : new SortedDictionary<string, string>(environment.ToDictionary(), StringComparer.Ordinal);
        if (site.Database != DatabaseKind.None)
        {
            env[ConnectionStringKey] = await CreateDatabaseAsync(site, ct);
        }
        if (site.UseRedis)
        {
            env[ServiceManager.RedisConnectionStringKey] = await RedisConnectionStringAsync(ct);
        }

        await RunOrThrow("site-create.sh", "Site creation failed", ct, new()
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

        // Also writes the nginx vhost and issues the certificate (see CompleteEdgeSetupAsync).
        await DeployAsync(site, ct);
    }

    private async Task<string> CreateDatabaseAsync(SiteDefinition site, CancellationToken ct)
    {
        var password = Shell.GeneratePassword();
        await RunOrThrow("db-create.sh", "Database creation failed", ct, new()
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
            // Encrypted by default (Microsoft.Data.SqlClient): the local server has a self-signed certificate.
            // 127.0.0.1, not localhost: SQL Server listens on IPv4 loopback only and clients may try ::1 first.
            DatabaseKind.SqlServer => $"Server=127.0.0.1,1433;Database={site.DatabaseName};User Id={site.DatabaseUser};Password={password};TrustServerCertificate=True",
            _ => throw new ArgumentOutOfRangeException(nameof(site)),
        };
    }

    private async Task<string> RedisConnectionStringAsync(CancellationToken ct)
    {
        var content = await host.ReadFileAsync(ServiceManager.SecretFile(ServiceKind.Redis), sudo: true, ct: ct);
        if (!EnvFile.Parse(content).TryGetValue("REDIS_PASSWORD", out var password))
            throw new InvalidOperationException("Redis is not installed on this server: install it from Services.");
        return $"localhost:6379,password={password}";
    }

    // --------------------------------------------------------------- update

    /// <summary>Pull, publish into a new release, then switch over with health check and auto-rollback.</summary>
    public async Task DeployAsync(SiteDefinition site, CancellationToken ct = default)
    {
        var build = await RunOrThrow("site-build.sh", "Build failed", ct, new()
        {
            ["SITE_ROOT"] = site.Root,
            ["SITE_USER"] = site.SystemUser,
            ["BRANCH"] = site.Branch,
            ["PROJECT_PATH"] = site.ProjectPath,
            ["DOTNET_CHANNEL"] = site.DotnetChannel,
            ["PERSISTENT_FOLDERS"] = string.Join(' ', site.PersistentFolders),
        });

        var release = ReadMarker(build.Output, "DD_RELEASE") ?? throw new InvalidOperationException("The build script did not report the release.");
        var entry = ReadMarker(build.Output, "DD_ENTRY") ?? throw new InvalidOperationException("The build script did not report the entry assembly.");

        if (site.EntryAssembly != entry || await host.ReadFileAsync(site.UnitFilePath, ct: ct) is null)
        {
            site.EntryAssembly = entry;
            await ApplyUnitAsync(site, ct);
        }

        await ActivateAsync(site, release, discardOnFailure: true, ct);
        site.LastDeployedAt = DateTimeOffset.UtcNow;
        await registry.SaveAsync(site, ct);

        await CompleteEdgeSetupAsync(site, ct);
    }

    /// <summary>
    /// Finishes what a failed first deploy left undone: the nginx vhost (written only once the
    /// app runs) and the Let's Encrypt certificate, if HTTPS was requested.
    /// </summary>
    private async Task CompleteEdgeSetupAsync(SiteDefinition site, CancellationToken ct)
    {
        if (await host.ReadFileAsync(site.NginxConfPath, ct: ct) is null)
        {
            await ApplyNginxAsync(site, ct);
        }

        if (site.EnableHttps && !site.HttpsCertificateIssued)
        {
            try
            {
                await IssueCertificateAsync(site, ct);
            }
            catch (DnsNotReadyException ex)
            {
                throw new InvalidOperationException("Deploy completed and site online over HTTP, but " + ex.Message);
            }
            catch (RemoteCommandException ex)
            {
                throw new RemoteCommandException(
                    "Deploy completed and site online over HTTP, but the HTTPS certificate was not issued " +
                    "(does DNS point to the server?). Try again from 'Enable / renew HTTPS'", ex.Result);
            }
        }
    }

    /// <summary>.csproj files tracked in the site's repository (current checkout).</summary>
    public async Task<IReadOnlyList<string>> ListProjectFilesAsync(SiteDefinition site, CancellationToken ct = default)
    {
        var src = Shell.Quote(site.Root + "/src");
        var result = await host.RunAsync($"git -C {src} ls-files '*.csproj'", stream: false, ct: ct);
        return result.Success
            ? result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];
    }

    public async Task ActivateAsync(SiteDefinition site, string release, bool discardOnFailure = false, CancellationToken ct = default)
    {
        await RunOrThrow("site-activate.sh", "Release activation failed", ct, new()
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
            "Invalid nginx configuration", ct);
    }

    /// <summary>
    /// certbot only obtains the certificate (nginx authenticator); the TLS server block is
    /// written by our template so nginx config stays fully managed by this tool.
    /// </summary>
    public async Task IssueCertificateAsync(SiteDefinition site, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(site.LetsEncryptEmail))
            throw new InvalidOperationException("Let's Encrypt email missing.");

        // Let's Encrypt allows only 5 failed validations per hostname per hour: check DNS first.
        await EnsureDnsPointsHereAsync(site, ct);

        var domains = string.Join(' ', site.Domains.Select(d => "-d " + Shell.Quote(d)));
        await SudoOrThrow(
            $"certbot certonly --nginx --non-interactive --agree-tos -m {Shell.Quote(site.LetsEncryptEmail)} " +
            $"--cert-name {Shell.Quote(site.Name)} {domains} --deploy-hook 'systemctl reload nginx'",
            "Certificate issuance failed", ct);

        site.HttpsCertificateIssued = true;
        await ApplyNginxAsync(site, ct);
        if (site.EntryAssembly is not null)
        {
            await ApplyUnitAsync(site, ct); // adds ASPNETCORE_HTTPS_PORT
            await RestartAsync(site, ct);
        }
        await registry.SaveAsync(site, ct);
    }

    /// <summary>
    /// Every domain must resolve (A or AAAA) and only to addresses of this server. A stray
    /// AAAA record is a classic failure: Let's Encrypt prefers IPv6 when it exists.
    /// </summary>
    public async Task EnsureDnsPointsHereAsync(SiteDefinition site, CancellationToken ct = default)
    {
        var ips = await host.RunAsync(
            "ip -o addr show scope global | awk '{print $4}' | cut -d/ -f1", stream: false, ct: ct);
        var serverIps = ips.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(System.Net.IPAddress.Parse).ToHashSet();
        // Behind 1:1 NAT (private address on the NIC) the public IP is unknown here: only check existence.
        var behindNat = !serverIps.Any(ip => ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !IsPrivate(ip));

        var problems = new List<string>();
        foreach (var domain in site.Domains)
        {
            var r = await host.RunAsync($"getent ahosts {Shell.Quote(domain)} | awk '{{print $1}}' | sort -u", stream: false, ct: ct);
            var resolved = r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(a => System.Net.IPAddress.TryParse(a, out var ip) ? ip : null).OfType<System.Net.IPAddress>()
                .Select(ip => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).Distinct().ToList();

            if (resolved.Count == 0)
                problems.Add($"{domain}: no A/AAAA record");
            else if (!behindNat && resolved.Where(ip => !serverIps.Contains(ip)).ToList() is { Count: > 0 } foreign)
                problems.Add($"{domain}: points to {string.Join(", ", foreign)}, which is not this server");
        }

        if (problems.Count > 0)
        {
            var expected = string.Join(" / ", serverIps.Where(ip => !IsPrivate(ip)));
            throw new DnsNotReadyException(
                "DNS not ready for HTTPS:\n  " + string.Join("\n  ", problems) +
                $"\nCreate the A records (and AAAA, if you use IPv6) pointing to {expected} and try again once they have propagated.");
        }
    }

    private static bool IsPrivate(System.Net.IPAddress ip)
    {
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            return ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal;
        var b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] is >= 64 and <= 127);
    }

    public Task RestartAsync(SiteDefinition site, CancellationToken ct = default) =>
        SudoOrThrow($"systemctl restart {site.ServiceName}", "Restart failed", ct);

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

    // ----------------------------------------------------------- deploy key

    /// <summary>SSH repository URLs need a key; public HTTPS repositories do not.</summary>
    public static bool NeedsDeployKey(SiteDefinition site) =>
        site.RepositoryUrl.StartsWith("git@", StringComparison.Ordinal) ||
        site.RepositoryUrl.StartsWith("ssh://", StringComparison.Ordinal);

    /// <summary>GitHub page where the deploy key is added, or null for other hosts.</summary>
    public static string? GitHubDeployKeysUrl(SiteDefinition site)
    {
        var m = System.Text.RegularExpressions.Regex.Match(site.RepositoryUrl,
            @"^(?:git@github\.com:|ssh://git@github\.com/)([^/]+)/([^/]+?)(?:\.git)?/?$");
        return m.Success ? $"https://github.com/{m.Groups[1].Value}/{m.Groups[2].Value}/settings/keys/new" : null;
    }

    /// <summary>Creates the site's key (or the replacement key while rotating) if missing.</summary>
    public async Task<DeployKeyInfo> EnsureDeployKeyAsync(SiteDefinition site, bool replacement = false, CancellationToken ct = default)
    {
        var r = await RunDeployKeyAsync(site, "ensure", replacement, ct);
        if (!r.Success) throw new RemoteCommandException("Generating the deploy key failed", r);
        return ParseDeployKey(r.Output);
    }

    public async Task<DeployKeyInfo> GetDeployKeyAsync(SiteDefinition site, CancellationToken ct = default)
    {
        var r = await RunDeployKeyAsync(site, "show", false, ct);
        if (!r.Success) throw new RemoteCommandException("Reading the deploy key failed", r);
        return ParseDeployKey(r.Output);
    }

    /// <summary>Checks that the key can read the repository and the branch exists. Never throws on denial.</summary>
    public async Task<CommandResult> TestDeployKeyAsync(SiteDefinition site, bool replacement = false, CancellationToken ct = default) =>
        await RunDeployKeyAsync(site, "test", replacement, ct);

    /// <summary>Makes the key the one git uses for the site (renaming a replacement key into place).</summary>
    public async Task ActivateDeployKeyAsync(SiteDefinition site, bool replacement = false, CancellationToken ct = default)
    {
        var r = await RunDeployKeyAsync(site, "activate", replacement, ct);
        if (!r.Success) throw new RemoteCommandException("Activating the deploy key failed", r);
    }

    /// <summary>Deletes a key that was never activated (wizard cancelled, rotation abandoned).</summary>
    public async Task DiscardDeployKeyAsync(SiteDefinition site, bool replacement = false, CancellationToken ct = default) =>
        await RunDeployKeyAsync(site, "discard", replacement, ct);

    private Task<CommandResult> RunDeployKeyAsync(SiteDefinition site, string action, bool replacement, CancellationToken ct) =>
        host.RunScriptAsync(ScriptLibrary.Render("site-deploykey.sh", new Dictionary<string, string?>
        {
            ["ACTION"] = action,
            ["SITE_NAME"] = site.Name,
            ["SITE_ROOT"] = site.Root,
            ["REPO_URL"] = site.RepositoryUrl,
            ["BRANCH"] = site.Branch,
            ["KEY_NAME"] = site.Name + "_ed25519" + (replacement ? ".new" : ""),
        }), stream: false, ct: ct);

    private static DeployKeyInfo ParseDeployKey(string output)
    {
        var active = ReadMarker(output, "DD_ACTIVE");
        return new DeployKeyInfo(
            ReadMarker(output, "DD_PUBKEY"),
            ReadMarker(output, "DD_FINGERPRINT"),
            active is { Length: > 0 } && active.Contains("/.ssh/deploydotnet/", StringComparison.Ordinal));
    }

    // --------------------------------------------------------------- remove

    public async Task RemoveAsync(SiteDefinition site, bool dropDatabase, bool deleteCertificate, CancellationToken ct = default)
    {
        await RunOrThrow("site-remove.sh", "Site removal failed", ct, new()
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
            await RunOrThrow("db-drop.sh", "Database removal failed", ct, new()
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

public sealed class DnsNotReadyException(string message) : InvalidOperationException(message);

/// <summary>A site's deploy key as found on the server. <see cref="InUse"/>: git already uses it.</summary>
public sealed record DeployKeyInfo(string? PublicKey, string? Fingerprint, bool InUse)
{
    public bool Exists => PublicKey is not null;
}
