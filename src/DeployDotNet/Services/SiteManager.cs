using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Providers;
using DeployDotNet.Templates;

namespace DeployDotNet.Services;

/// <summary>Add / update / remove sites on the server.</summary>
public sealed class SiteManager(RemoteHost host, SiteRegistry registry)
{
    public RemoteHost Host => host;

    // ------------------------------------------------------------------ add

    /// <param name="environment">Variables to start with (from an export); the credentials the tool generates win.</param>
    public async Task CreateAsync(SiteDefinition site, IReadOnlyDictionary<string, string>? environment = null, CancellationToken ct = default)
    {
        if (await registry.GetAsync(site.Name, ct) is not null)
            throw new InvalidOperationException($"The site {site.Name} already exists.");

        var env = environment is null
            ? new SortedDictionary<string, string>(StringComparer.Ordinal)
            : new SortedDictionary<string, string>(environment.ToDictionary(), StringComparer.Ordinal);
        var provider = SiteProviders.For(site);
        if (site.SharesWith is not null)
        {
            await JoinDataAsync(site, env, ct);
        }
        else if (site.Database != DatabaseKind.None)
        {
            // Creating it again would change the password of the user, and lock the other site out.
            var clash = (await registry.ListAsync(ct)).FirstOrDefault(s => s.Database == site.Database &&
                (s.DatabaseName == site.DatabaseName || s.DatabaseUser == site.DatabaseUser));
            if (clash is not null)
                throw new InvalidOperationException($"Database {site.DatabaseName} / user {site.DatabaseUser} is already used by {clash.Name}.");
            var password = await CreateDatabaseAsync(site, ct);
            foreach (var (k, v) in provider.DatabaseEnvironment(site, password)) env[k] = v;
        }
        if (site.UseRedis)
        {
            foreach (var (k, v) in provider.RedisEnvironment(await RedisPasswordAsync(ct))) env[k] = v;
        }
        provider.EnsureSecrets(site, env);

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

    /// <summary>Gives a site the database and the keys of the one it shares its data with.</summary>
    private async Task JoinDataAsync(SiteDefinition site, SortedDictionary<string, string> env, CancellationToken ct)
    {
        var owner = await registry.GetAsync(site.SharesWith!, ct)
            ?? throw new InvalidOperationException($"The site {site.SharesWith}, whose data {site.Name} uses, does not exist on this server.");
        if (owner.Kind != site.Kind || owner.SharesWith is not null)
            throw new InvalidOperationException($"{site.Name} cannot share the data of {owner.Name}.");
        if (owner.CurrentRelease is null)
            throw new InvalidOperationException($"Deploy {owner.Name} first: {site.Name} uses its data.");

        (site.Database, site.DatabaseName, site.DatabaseUser) = (owner.Database, owner.DatabaseName, owner.DatabaseUser);
        var provider = SiteProviders.For(site);
        var ownerEnv = await ReadEnvAsync(owner, ct);
        foreach (var key in provider.ManagedEnvKeys(site).Concat(provider.SharedSecretKeys))
        {
            if (ownerEnv.TryGetValue(key, out var value)) env[key] = value;
            else env.Remove(key);
        }
    }

    /// <summary>Creates the database and its user; returns the generated password.</summary>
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
        return password;
    }

    private async Task<string> RedisPasswordAsync(CancellationToken ct)
    {
        var content = await host.ReadFileAsync(ServiceManager.SecretFile(ServiceKind.Redis), sudo: true, ct: ct);
        if (!EnvFile.Parse(content).TryGetValue("REDIS_PASSWORD", out var password))
            throw new InvalidOperationException("Redis is not installed on this server: install it from Services.");
        return password;
    }

    // --------------------------------------------------------------- update

    /// <summary>Pull, build a new release, then switch over with health check and auto-rollback.</summary>
    public async Task DeployAsync(SiteDefinition site, CancellationToken ct = default)
    {
        var provider = SiteProviders.For(site);
        var env = await ReadEnvAsync(site, ct);
        // A feature turned on after creation, or an import without variables, may need new ones.
        if (provider.EnsureSecrets(site, env)) await WriteEnvAsync(site, env, ct);

        await InstallRequirementsAsync(site, ct);
        var build = await RunOrThrow(provider.BuildScript(site, env), "Build failed", ct);
        var release = ReadMarker(build.Output, "DD_RELEASE") ?? throw new InvalidOperationException("The build script did not report the release.");
        var changed = provider.ApplyBuildResult(site, key => ReadMarker(build.Output, key));
        if (changed || await host.ReadFileAsync(site.UnitFilePath, ct: ct) is null)
        {
            await ApplyUnitsAsync(site, ct);
        }

        await ActivateAsync(site, release, freshBuild: true, ct);
        site.LastDeployedAt = DateTimeOffset.UtcNow;
        await registry.SaveAsync(site, ct);

        await CompleteEdgeSetupAsync(site, ct);
    }

    private async Task InstallRequirementsAsync(SiteDefinition site, CancellationToken ct)
    {
        if (site.SystemPackages.Count == 0 && site.PostgresExtensions.Count == 0) return;
        await RunOrThrow("site-requirements.sh", "Installing what the app needs failed", ct, new()
        {
            ["SYSTEM_PACKAGES"] = string.Join(' ', site.SystemPackages),
            ["PG_EXTENSIONS"] = site.Database == DatabaseKind.PostgreSql ? string.Join(' ', site.PostgresExtensions) : "",
            ["DB_NAME"] = site.DatabaseName,
        });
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

    /// <summary>Files tracked in the site's repository (current checkout) that match a git pathspec.</summary>
    public async Task<IReadOnlyList<string>> ListRepositoryFilesAsync(SiteDefinition site, string[] pathspecs, CancellationToken ct = default)
    {
        var src = Shell.Quote(site.Root + "/src");
        var result = await host.RunAsync($"git -C {src} ls-files {string.Join(' ', pathspecs.Select(Shell.Quote))}", stream: false, ct: ct);
        return result.Success
            ? result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];
    }

    /// <param name="freshBuild">A new deploy: runs what belongs to it only once (migrations), and deletes the release if it fails.</param>
    public async Task ActivateAsync(SiteDefinition site, string release, bool freshBuild = false, CancellationToken ct = default)
    {
        await RunOrThrow(WithReleaseHook(site, "site-activate.sh", freshBuild, new()
        {
            ["SITE_ROOT"] = site.Root,
            ["SERVICE"] = site.ServiceName,
            ["WORKER_UNITS"] = WorkerUnits(site),
            ["RELEASE"] = release,
            ["PORT"] = site.InternalPort.ToString(),
            ["HEALTH_PATH"] = site.HealthCheckPath,
            ["KEEP_RELEASES"] = site.KeepReleases.ToString(),
            ["DISCARD_ON_FAILURE"] = freshBuild ? "1" : "0",
        }), "Release activation failed", ct);
        site.CurrentRelease = release;
        await registry.SaveAsync(site, ct);
    }

    public async Task<IReadOnlyList<string>> ListReleasesAsync(SiteDefinition site, CancellationToken ct = default)
    {
        var result = await host.RunAsync($"ls -1 {Shell.Quote(site.Root + "/releases")} | sort -r", stream: false, ct: ct);
        return result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <summary>
    /// Writes the site's systemd units and the files they need, enables them and removes those that are
    /// no longer in the manifest. Running services keep the old definition until restarted.
    /// </summary>
    public async Task ApplyUnitsAsync(SiteDefinition site, CancellationToken ct = default)
    {
        var provider = SiteProviders.For(site);
        foreach (var file in provider.ConfigFiles(site))
            await host.WriteFileAsync(file.Path, file.Content, file.Mode, ct: ct);

        var units = provider.Units(site);
        foreach (var unit in units)
            await host.WriteFileAsync(unit.Path, unit.Content, ct: ct);

        await RunOrThrow(new ScriptCall("site-units.sh", new Dictionary<string, string?>
        {
            ["SERVICE"] = site.ServiceName,
            ["UNIT_FILES"] = string.Join(' ', units.Select(u => u.FileName)),
            ["ENABLE_UNITS"] = string.Join(' ', units.SelectMany(u => u.Units)),
        }), "Updating the systemd services failed", ct);
    }

    /// <summary>Rewrites the services after a change of settings and restarts the site, if it has been built.</summary>
    public async Task ApplySettingsAsync(SiteDefinition site, CancellationToken ct = default)
    {
        if (!SiteProviders.For(site).CanRun(site)) return;
        await ApplyUnitsAsync(site, ct);
        await RestartAsync(site, ct);
    }

    /// <summary>
    /// Puts back a manifest whose replacement could not be deployed: rewrites and restarts only what the
    /// failed attempt got to change.
    /// </summary>
    public async Task RevertSettingsAsync(SiteDefinition previous, CancellationToken ct = default)
    {
        await registry.SaveAsync(previous, ct);
        var provider = SiteProviders.For(previous);
        if (!provider.CanRun(previous)) return;

        var units = provider.Units(previous);
        var expected = provider.ConfigFiles(previous).Select(f => (f.Path, f.Content)).Concat(units.Select(u => (u.Path, u.Content)));
        var changed = false;
        foreach (var (path, content) in expected)
            changed |= await host.ReadFileAsync(path, sudo: true, ct: ct) is not { } current || current.TrimEnd() != content.ReplaceLineEndings("\n").TrimEnd();

        var present = await host.RunAsync($"cd {RemotePaths.SystemdDir} && ls -1 {previous.ServiceName}.*service", stream: false, ct: ct);
        changed |= present.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(f => units.All(u => u.FileName != f));

        if (changed) await ApplySettingsAsync(previous, ct);
    }

    /// <summary>Processes beside the web one, space separated.</summary>
    private static string WorkerUnits(SiteDefinition site) =>
        string.Join(' ', SiteProviders.For(site).Units(site).Skip(1).SelectMany(u => u.Units));

    private static ScriptCall WithReleaseHook(SiteDefinition site, string script, bool freshBuild, Dictionary<string, string?> variables)
    {
        if (SiteProviders.For(site).ReleaseHook(site, migrate: freshBuild) is not { } hook)
            return new ScriptCall(script, variables, "services-common.sh");
        foreach (var (k, v) in hook.Variables) variables[k] = v;
        return new ScriptCall(script, variables, "services-common.sh", hook.Name);
    }

    public async Task ApplyNginxAsync(SiteDefinition site, CancellationToken ct = default)
    {
        await host.WriteFileAsync(site.NginxConfPath, NginxSiteTemplate.Render(site), ct: ct);
        await SudoOrThrow(
            $"ln -sfn {Shell.Quote(site.NginxConfPath)} {Shell.Quote(site.NginxEnabledPath)} && nginx -t && systemctl reload nginx",
            "Invalid nginx configuration", ct);
    }

    /// <summary>
    /// Puts <see cref="SiteDefinition.Access"/> in force. The password is needed the first time and when the
    /// username changes; null keeps the one the server has.
    /// </summary>
    public async Task ProtectAsync(SiteDefinition site, string? password = null, CancellationToken ct = default)
    {
        var previous = await registry.GetAsync(site.Name, ct);
        if (password is not null) await WriteAccessFileAsync(site, password, ct);
        await SaveWithNginxAsync(site, previous?.Access, ct);
    }

    /// <summary>Opens the site to everyone.</summary>
    public async Task UnprotectAsync(SiteDefinition site, CancellationToken ct = default)
    {
        var previous = site.Access;
        site.Access = null;
        await SaveWithNginxAsync(site, previous, ct);
        await SudoOrThrow($"rm -f {Shell.Quote(site.AccessFilePath)}", "Removing the credentials failed", ct);
    }

    /// <summary>Stores the credentials nginx checks. A new site needs them before <see cref="CreateAsync"/>.</summary>
    public Task WriteAccessFileAsync(SiteDefinition site, string password, CancellationToken ct = default) =>
        RunOrThrow("access-set.sh", "Saving the credentials failed", ct, new()
        {
            ["ACCESS_FILE"] = site.AccessFilePath,
            ["ACCESS_USER"] = site.Access?.User ?? throw new InvalidOperationException("The site is not protected."),
            ["ACCESS_PASSWORD"] = password,
        });

    private async Task SaveWithNginxAsync(SiteDefinition site, AccessProtection? previous, CancellationToken ct)
    {
        await registry.SaveAsync(site, ct);
        try
        {
            await ApplyNginxAsync(site, ct);
        }
        catch
        {
            // Never leave nginx and the manifest out of step.
            site.Access = previous;
            await registry.SaveAsync(site, ct);
            await ApplyNginxAsync(site, ct);
            throw;
        }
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
        await registry.SaveAsync(site, ct);
        await ApplySettingsAsync(site, ct); // the app must know its public address is now https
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
        RunOrThrow(WithReleaseHook(site, "site-restart.sh", freshBuild: false, new()
        {
            ["SITE_ROOT"] = site.Root,
            ["SERVICE"] = site.ServiceName,
            ["WORKER_UNITS"] = WorkerUnits(site),
        }), "Restart failed", ct);

    /// <summary>Runs an artisan command in the active release of a Laravel site, with the site's variables.</summary>
    public Task<CommandResult> RunArtisanAsync(SiteDefinition site, IEnumerable<string> arguments, CancellationToken ct = default) =>
        RunOrThrow(WithReleaseHook(site, "site-artisan.sh", freshBuild: false, new()
        {
            ["SITE_ROOT"] = site.Root,
            ["ARGUMENTS"] = string.Join('\n', arguments),
        }), "The artisan command failed", ct);

    /// <summary>Composer packages (vendor/name) installed in the active release.</summary>
    public async Task<IReadOnlySet<string>> InstalledPackagesAsync(SiteDefinition site, CancellationToken ct = default)
    {
        var vendor = Shell.Quote(site.CurrentPath + "/vendor");
        var r = await host.RunAsync($"cd {vendor} 2>/dev/null && ls -1d */* || true", sudo: true, stream: false, ct: ct);
        return r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
    }

    public async Task<string> StatusAsync(SiteDefinition site, string? unit = null, int logLines = 50, CancellationToken ct = default)
    {
        var names = unit is not null || !SiteProviders.For(site).CanRun(site)
            ? [unit ?? site.ServiceName]
            : SiteProviders.For(site).Units(site).SelectMany(u => u.Units).ToList();
        var units = string.Join(' ', names);
        var logs = string.Join(' ', names.Select(n => "-u " + n));
        var r = await host.RunAsync(
            $"systemctl status {units} --no-pager -n 0; echo; journalctl {logs} -n {logLines} --no-pager",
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

    // --------------------------------------------------------------- files

    /// <summary>The persistent folder that is, or contains, this path relative to the app; null if there is none.</summary>
    public static string? PersistentFolderOf(SiteDefinition site, string path) =>
        SiteProviders.For(site).BuiltInPersistentFolders.Concat(site.PersistentFolders)
            .FirstOrDefault(f => $"{path}/".StartsWith(f + "/", StringComparison.Ordinal));

    /// <summary>Copies the content of a local folder into the site's shared folder, owned by the app's user.</summary>
    /// <param name="destination">Relative to the shared folder (and to the app, inside a persistent folder).</param>
    /// <param name="overwrite">Replace files with the same name; otherwise they are kept.</param>
    public async Task UploadFolderAsync(SiteDefinition site, FolderArchive folder, string destination, bool overwrite,
        Action<long, long>? progress = null, CancellationToken ct = default)
    {
        if (!PersistentFolder.IsValid(destination)) throw new InvalidOperationException($"Invalid destination: {destination}");

        string archive;
        try { archive = await host.UploadArchiveAsync(folder, progress, ct); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Reading the local folder failed: {ex.Message}", ex);
        }
        try
        {
            await RunOrThrow("site-upload.sh", "Upload failed", ct, new()
            {
                ["SITE_USER"] = site.SystemUser,
                ["SHARED_PATH"] = site.SharedPath,
                ["ARCHIVE"] = archive,
                ["DESTINATION"] = destination,
                ["PERSISTENT_FOLDER"] = PersistentFolderOf(site, destination),
                ["OVERWRITE"] = overwrite ? "1" : "0",
            });
        }
        finally
        {
            host.DeleteUploaded(archive);
        }
    }

    // --------------------------------------------------------------- remove

    public async Task RemoveAsync(SiteDefinition site, bool dropDatabase, bool deleteCertificate, CancellationToken ct = default)
    {
        var users = (await registry.ListAsync(ct)).Where(s => s.SharesWith == site.Name).Select(s => s.Name).ToList();
        if (users.Count > 0)
            throw new InvalidOperationException($"{string.Join(", ", users)} uses the data of {site.Name}: remove it first.");

        // A site called "shop-database" has keys that begin like those of "shop": never touch them.
        var prefixes = SiteProviders.For(site).RedisKeyPrefixes(site);
        var otherPrefixes = prefixes.Count == 0 ? [] : (await registry.ListAsync(ct))
            .Where(s => s.Name != site.Name).SelectMany(s => SiteProviders.For(s).RedisKeyPrefixes(s));

        await RunOrThrow("site-remove.sh", "Site removal failed", ct, new()
        {
            ["SITE_NAME"] = site.Name,
            ["SITE_USER"] = site.SharesWith is null ? site.SystemUser : "",
            ["SITE_ROOT"] = site.Root,
            ["SITE_HOME"] = site.HomePath,
            ["SERVICE"] = site.ServiceName,
            ["UNIT_FILE"] = site.UnitFilePath,
            ["NGINX_CONF"] = site.NginxConfPath,
            ["NGINX_ENABLED"] = site.NginxEnabledPath,
            ["ENV_FILE"] = site.EnvFilePath,
            ["CONFIG_FILES"] = $"{site.DefaultsFilePath} {site.CaddyfilePath} {site.AccessFilePath} {site.PhpIniPath}",
            ["MANIFEST"] = site.ManifestPath,
            ["DELETE_CERT"] = deleteCertificate ? "1" : "0",
            ["REDIS_PREFIXES"] = string.Join(' ', prefixes),
            ["REDIS_KEEP_PREFIXES"] = string.Join(' ', otherPrefixes),
        });

        if (dropDatabase && site.SharesWith is null && site.Database != DatabaseKind.None)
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

    private Task<CommandResult> RunOrThrow(string script, string error, CancellationToken ct, Dictionary<string, string?> vars) =>
        RunOrThrow(new ScriptCall(script, vars), error, ct);

    private async Task<CommandResult> RunOrThrow(ScriptCall script, string error, CancellationToken ct)
    {
        var result = await host.RunScriptAsync(script.Render(), ct: ct);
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
