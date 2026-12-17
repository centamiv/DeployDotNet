using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Services;
using Spectre.Console;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

public sealed class UpdateSiteMenu(SiteManager manager, SiteRegistry registry, string serverName)
{
    private enum Action { Deploy, Rollback, Restart, Status, Env, Settings, Domains, Branch, DeployKey, Https, RegenerateConfig, Export, Back }

    private static readonly Dictionary<Action, string> Labels = new()
    {
        [Action.Deploy] = "Deploy the latest version (pull + publish)",
        [Action.Rollback] = "Roll back to a previous release",
        [Action.Restart] = "Restart service",
        [Action.Status] = "Status and logs",
        [Action.Env] = "Environment variables / secrets",
        [Action.Settings] = "Settings (.csproj project, .NET, environment, health check)",
        [Action.Domains] = "Domains (add, change, remove)",
        [Action.Branch] = "Change branch",
        [Action.DeployKey] = "GitHub deploy key (show, verify, regenerate)",
        [Action.Https] = "Enable / renew HTTPS",
        [Action.RegenerateConfig] = "Regenerate systemd + nginx configuration",
        [Action.Export] = "Export configuration to a file (to restore or move the site)",
        [Action.Back] = Back,
    };

    private async Task DeployKeyAsync(SiteDefinition site)
    {
        Header($"Deploy key — {site.Name}");
        if (!SiteManager.NeedsDeployKey(site))
        {
            AnsiConsole.MarkupLine("The repository uses HTTPS: the server downloads it without a key (public repository).");
            return;
        }

        DeployKeyInfo key;
        try { key = await manager.GetDeployKeyAsync(site); }
        catch (RemoteCommandException ex) { AnsiConsole.MarkupLine($"[red]✘ {Markup.Escape(ex.Message)}[/]"); return; }

        if (!key.Exists)
        {
            AnsiConsole.MarkupLine("This site has no deploy key: the server uses the login user's general SSH key " +
                                   "(sites created by earlier versions). With a dedicated key the server can read only this repository.");
            if (!AnsiConsole.Confirm("Generate a deploy key for this site?", true)) return;
            await RotateAsync(site, replacement: false);
            return;
        }

        DeployKeyUi.Show(site, key, serverName);
        AnsiConsole.MarkupLine(key.InUse
            ? "[green]In use: git uses this key for the site.[/]"
            : "[yellow]Not in use yet: verify access to activate it.[/]");

        const string verify = "Verify access to the repository";
        const string regenerate = "Regenerate the key (replaces the current one)";
        var choice = Choose("Action", [verify, regenerate, Back]);
        if (choice == verify)
        {
            var r = await manager.TestDeployKeyAsync(site);
            var branches = DeployKeyUi.ParseBranchCheck(r);
            if (r.Success || branches is not null)
            {
                if (branches is null) AnsiConsole.MarkupLine("[green]✔ Access works.[/]");
                else
                {
                    DeployKeyUi.ReportMissingBranch(site, branches);
                    if (branches.Length > 0) AnsiConsole.MarkupLine("[grey]Change it from \"Change branch\" in this menu.[/]");
                }
                if (!key.InUse) await UiHelpers.RunAsync("Activating the deploy key", () => manager.ActivateDeployKeyAsync(site));
            }
            else
            {
                foreach (var l in r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(4))
                    AnsiConsole.MarkupLine($"[grey]{Markup.Escape(l)}[/]");
                AnsiConsole.MarkupLine("[red]✘ Access denied: the key is not (or no longer) among the repository's deploy keys.[/]");
            }
        }
        else if (choice == regenerate &&
                 AnsiConsole.Confirm("Generate a new key? The current one stays in use until the new one works.", false))
        {
            await RotateAsync(site, replacement: true, oldFingerprint: key.Fingerprint);
        }
    }

    /// <summary>
    /// New key → shown → verified → activated. Until verified the site keeps fetching as before,
    /// so abandoning half-way never breaks deploys.
    /// </summary>
    private async Task RotateAsync(SiteDefinition site, bool replacement, string? oldFingerprint = null)
    {
        DeployKeyInfo? key = null;
        if (!await UiHelpers.RunAsync("Generating the deploy key", async () => key = await manager.EnsureDeployKeyAsync(site, replacement)))
            return;

        if (!await DeployKeyUi.AuthorizeAsync(manager, site, key!, serverName, replacement))
        {
            await manager.DiscardDeployKeyAsync(site, replacement);
            AnsiConsole.MarkupLine("[yellow]Cancelled: the new key was deleted, the site keeps using the previous one.[/]");
            return;
        }

        if (await UiHelpers.RunAsync("Activating the deploy key", () => manager.ActivateDeployKeyAsync(site, replacement)))
        {
            AnsiConsole.MarkupLine(oldFingerprint is not null
                ? $"Now remove the old deploy key from GitHub (fingerprint [bold]{Markup.Escape(oldFingerprint)}[/]): it is no longer needed."
                : "The site now uses its own deploy key.");
        }
    }

    public async Task RunAsync()
    {
        var sites = await registry.ListAsync();
        if (sites.Count == 0) { AnsiConsole.MarkupLine("[yellow]No sites configured.[/]"); return; }

        var name = Choose("Which site?", sites.Select(s => s.Name).Append(Back));
        if (name == Back) return;

        while (true)
        {
            // Always reload: the manifest on the server is the source of truth.
            var site = await registry.GetAsync(name);
            if (site is null) return;

            Header($"Manage {site.Name} — release {site.CurrentRelease ?? "-"}");
            var action = Choose("Action", Enum.GetValues<Action>(), a => Labels[a]);
            switch (action)
            {
                case Action.Back: return;
                case Action.Deploy:
                    await DeployAsync(site);
                    break;
                case Action.Rollback: await RollbackAsync(site); break;
                case Action.Restart:
                    await UiHelpers.RunAsync("Restart", () => manager.RestartAsync(site));
                    break;
                case Action.Status:
                    AnsiConsole.WriteLine(await manager.StatusAsync(site));
                    break;
                case Action.Env: await EditEnvAsync(site); break;
                case Action.Settings: await EditSettingsAsync(site); break;
                case Action.Domains: await DomainsAsync(site); break;
                case Action.Branch:
                    site.Branch = Ask("New branch:", site.Branch);
                    await registry.SaveAsync(site);
                    if (AnsiConsole.Confirm("Deploy now?"))
                        await DeployAsync(site);
                    break;
                case Action.DeployKey: await DeployKeyAsync(site); break;
                case Action.Export: await ExportSitesUi.RunAsync(manager, [site], manager.Host, site.Name); break;
                case Action.Https: await HttpsAsync(site); break;
                case Action.RegenerateConfig:
                    await UiHelpers.RunAsync("Regenerating the configuration", async () =>
                    {
                        await manager.ApplyUnitAsync(site);
                        await manager.ApplyNginxAsync(site);
                        await manager.RestartAsync(site);
                    });
                    break;
            }
        }
    }

    private async Task EditSettingsAsync(SiteDefinition site)
    {
        const string project = "Project (.csproj)", channel = ".NET SDK", environment = "ASPNETCORE_ENVIRONMENT",
            health = "Health check path", keep = "Releases to keep", persistent = "Persistent folders";

        var choice = Choose("Setting to change", new[] { project, channel, environment, persistent, health, keep, Back }, c => c switch
        {
            project => $"{c}: {site.ProjectPath}",
            channel => $"{c}: {site.DotnetChannel}",
            environment => $"{c}: {site.AspNetCoreEnvironment}",
            health => $"{c}: {site.HealthCheckPath}",
            keep => $"{c}: {site.KeepReleases}",
            persistent => $"{c}: {(site.PersistentFolders.Count == 0 ? "none" : string.Join(", ", site.PersistentFolders))}",
            _ => c,
        });

        var needsDeploy = false;
        var needsUnit = false;
        switch (choice)
        {
            case Back: return;
            case project:
                site.ProjectPath = await ChooseProjectAsync(site);
                needsDeploy = true;
                break;
            case channel:
                site.DotnetChannel = Choose(".NET SDK", ServerProvisioner.SupportedChannels);
                needsDeploy = true;
                break;
            case environment:
                site.AspNetCoreEnvironment = Ask("ASPNETCORE_ENVIRONMENT:", site.AspNetCoreEnvironment);
                needsUnit = true;
                break;
            case persistent:
                var folders = AddSiteWizard.AskPersistentFolders(site.PersistentFolders);
                if (folders.SequenceEqual(site.PersistentFolders)) { AnsiConsole.MarkupLine("Nothing changed."); return; }
                var removed = site.PersistentFolders.Except(folders).ToList();
                site.PersistentFolders = folders;
                if (removed.Count > 0)
                    AnsiConsole.MarkupLine($"[yellow]No longer persistent: {Markup.Escape(string.Join(", ", removed))}. " +
                                           $"Their content stays in {Markup.Escape(site.SharedPath)} until you delete it.[/]");
                AnsiConsole.MarkupLine("[grey]Takes effect with the next deploy.[/]");
                needsDeploy = true;
                break;
            case health:
                site.HealthCheckPath = Ask("Health check path (e.g. / or /health):", site.HealthCheckPath,
                    v => v.StartsWith('/') && !v.Any(char.IsWhiteSpace), "Must start with '/'");
                break;
            case keep:
                site.KeepReleases = AnsiConsole.Prompt(new TextPrompt<int>("Releases to keep:")
                    .DefaultValue(site.KeepReleases)
                    .Validate(n => n is >= 2 and <= 50 ? ValidationResult.Success() : ValidationResult.Error("Between 2 and 50")));
                break;
        }

        await registry.SaveAsync(site);
        AnsiConsole.MarkupLine("[green]Setting saved.[/]");

        if (needsUnit && site.EntryAssembly is not null)
        {
            await UiHelpers.RunAsync("Updating the service", async () =>
            {
                await manager.ApplyUnitAsync(site);
                await manager.RestartAsync(site);
            });
        }
        if (needsDeploy && AnsiConsole.Confirm("Deploy now?"))
        {
            await DeployAsync(site);
        }
    }

    /// <summary>
    /// Deploys; if the app failed because it writes inside its release folder, offers to make that folder
    /// persistent and deploy again.
    /// </summary>
    private async Task DeployAsync(SiteDefinition site)
    {
        string? failure = null;
        var ok = await UiHelpers.RunAsync($"Deploy {site.Name}", async () =>
        {
            try { await manager.DeployAsync(site); }
            catch (RemoteCommandException ex) { failure = ex.Result.Output; throw; }
        });
        if (ok || failure is null || PersistentFolderHint.Detect(failure) is not { } folder) return;

        var folders = site.PersistentFolders.Append(folder).Distinct().ToList();
        if (site.PersistentFolders.Contains(folder) || folders.Count > PersistentFolder.Max || PersistentFolder.Overlap(folders)) return;
        if (!AnsiConsole.Confirm($"Make {Markup.Escape(folder)} a persistent folder and deploy again?", true)) return;

        site.PersistentFolders = folders;
        await registry.SaveAsync(site);
        await UiHelpers.RunAsync($"Deploy {site.Name}", () => manager.DeployAsync(site));
    }

    /// <summary>Lets the user pick a .csproj found in the repository, or type a path.</summary>
    private async Task<string> ChooseProjectAsync(SiteDefinition site)
    {
        const string manual = "Enter it manually...";
        var projects = await manager.ListProjectFilesAsync(site);
        if (projects.Count > 0)
        {
            var picked = Choose("Project to publish (from the repository)", projects.Append(manual));
            if (picked != manual) return picked;
        }
        return Ask("Path of the .csproj in the repo:", site.ProjectPath,
            AddSiteWizard.IsValidProjectPath, "Relative path of a .csproj file");
    }

    private async Task RollbackAsync(SiteDefinition site)
    {
        var releases = (await manager.ListReleasesAsync(site)).Where(r => r != site.CurrentRelease).ToList();
        if (releases.Count == 0) { AnsiConsole.MarkupLine("[yellow]No previous release available.[/]"); return; }
        var release = Choose("Release to activate", releases.Append(Back));
        if (release == Back) return;
        await UiHelpers.RunAsync($"Rolling back to {release}", () => manager.ActivateAsync(site, release));
    }

    /// <summary>
    /// Replaces the site's domain list: nginx is rewritten and, if the site has a certificate, it is
    /// reissued for the new list (after checking DNS, to stay within Let's Encrypt's limits).
    /// </summary>
    private async Task DomainsAsync(SiteDefinition site)
    {
        Header($"Domains — {site.Name}");
        AnsiConsole.MarkupLine($"Current domains: [bold]{Markup.Escape(string.Join(", ", site.Domains))}[/]");
        AnsiConsole.MarkupLine("[grey]Enter the complete list of the site's domains (to add one, keep the current ones too).[/]");

        var others = (await registry.ListAsync()).Where(o => o.Name != site.Name).ToList();
        var old = site.Domains.ToList();
        List<string> domains;
        while (true)
        {
            domains = Ask("Domains (separated by spaces or commas):", string.Join(' ', old),
                    v => AddSiteWizard.ParseDomains(v) is { Count: > 0 } d && d.All(x => Shell.DomainRegex().IsMatch(x)),
                    "Enter at least one valid domain")
                .Pipe(AddSiteWizard.ParseDomains);
            var clashes = others.SelectMany(o => o.Domains.Intersect(domains).Select(d => $"{d} is already used by {o.Name}")).ToList();
            if (clashes.Count == 0) break;
            foreach (var c in clashes) AnsiConsole.MarkupLine($"[red]✘ {Markup.Escape(c)}[/]");
        }

        var added = domains.Except(old).ToList();
        var removed = old.Except(domains).ToList();
        if (added.Count == 0 && removed.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]Nothing changed.[/]");
            return;
        }
        if (added.Count > 0) AnsiConsole.MarkupLine($"[green]+ {Markup.Escape(string.Join(", ", added))}[/]");
        if (removed.Count > 0) AnsiConsole.MarkupLine($"[red]- {Markup.Escape(string.Join(", ", removed))}[/]");

        site.Domains = domains;
        var reissue = site.HttpsCertificateIssued;
        if (reissue)
        {
            try
            {
                await manager.EnsureDnsPointsHereAsync(site);
                AnsiConsole.MarkupLine("The HTTPS certificate will be renewed for the new domains.");
            }
            catch (DnsNotReadyException ex)
            {
                AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(ex.Message)}[/]");
                AnsiConsole.MarkupLine("If you save now, the current domains keep HTTPS but the new ones get an invalid certificate " +
                                       "until you renew it from 'Enable / renew HTTPS', once DNS is ready.");
                reissue = false;
            }
        }
        else if (site.EnableHttps)
        {
            AnsiConsole.MarkupLine("[grey]HTTPS is requested but the certificate has not been issued yet: enable it from 'Enable / renew HTTPS' once DNS is ready.[/]");
        }
        if (!AnsiConsole.Confirm("Apply the new domains?", reissue || !site.HttpsCertificateIssued)) return;

        await UiHelpers.RunAsync("Updating the domains", async () =>
        {
            await registry.SaveAsync(site);
            try
            {
                await manager.ApplyNginxAsync(site);
            }
            catch
            {
                // Never leave nginx and the manifest out of step: go back to the previous domains.
                site.Domains = old;
                await registry.SaveAsync(site);
                await manager.ApplyNginxAsync(site);
                throw;
            }
            if (reissue) await manager.IssueCertificateAsync(site);
        });
    }

    private async Task HttpsAsync(SiteDefinition site)
    {
        site.EnableHttps = true;
        site.LetsEncryptEmail = Ask("Email for Let's Encrypt:", site.LetsEncryptEmail, v => v.Contains('@'), "Invalid email");
        if (!AnsiConsole.Confirm("Do you accept the Let's Encrypt terms of service (https://letsencrypt.org/repository/)?", false)) return;
        await UiHelpers.RunAsync("HTTPS certificate", () => manager.IssueCertificateAsync(site));
    }

    private async Task EditEnvAsync(SiteDefinition site)
    {
        const string add = "+ Add / change", remove = "- Remove", save = "Save and restart";
        var env = await manager.ReadEnvAsync(site);
        var changed = false;
        while (true)
        {
            var table = new Table().AddColumns("Variable", "Key in the app", "Value").Border(TableBorder.Simple);
            foreach (var (k, v) in env) table.AddRow(Markup.Escape(k), $"[grey]{Markup.Escape(Shell.ToConfigKey(k))}[/]", Mask(v));
            AnsiConsole.Write(table);
            AnsiConsole.MarkupLine("[grey]You can write the key as the app reads it (e.g. Smtp:Password): it is saved as Smtp__Password.[/]");

            var choice = Choose("Environment variables", new[] { add, remove, save, Back });
            if (choice == Back)
            {
                if (!changed || AnsiConsole.Confirm("Discard the changes?", false)) return;
                continue;
            }
            if (choice == add)
            {
                var key = Shell.ToEnvKey(Ask("Key (e.g. Smtp:Password):",
                    validate: k => Shell.EnvKeyRegex().IsMatch(Shell.ToEnvKey(k)),
                    error: "Letters, digits, '_' and ':' for sections; must start with a letter"));
                AnsiConsole.MarkupLine($"[grey]Variable: {Markup.Escape(key)} → in the app: {Markup.Escape(Shell.ToConfigKey(key))}[/]");
                if (env.ContainsKey(key) && !AnsiConsole.Confirm($"{Markup.Escape(key)} already exists: overwrite it?", true)) continue;
                env[key] = AskSecret("Value:");
                changed = true;
            }
            else if (choice == remove && env.Count > 0)
            {
                env.Remove(Choose("Key to remove", env.Keys));
                changed = true;
            }
            else if (choice == save)
            {
                await UiHelpers.RunAsync("Saving the variables", async () =>
                {
                    await manager.WriteEnvAsync(site, env);
                    await manager.RestartAsync(site);
                });
                return;
            }
        }
    }

    private static string Mask(string v) => v.Length <= 4 ? "****" : Markup.Escape(v[..2]) + "…" + $"[grey]({v.Length} chars)[/]";
}
