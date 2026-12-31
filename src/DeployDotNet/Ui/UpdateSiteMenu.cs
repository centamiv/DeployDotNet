using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Providers;
using DeployDotNet.Services;
using DeployDotNet.Templates;
using Spectre.Console;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

public sealed class UpdateSiteMenu(SiteManager manager, SiteRegistry registry, ServiceManager services, string serverName)
{
    private enum Action { Deploy, Rollback, Restart, Status, Env, Upload, Settings, Domains, Access, Branch, DeployKey, Https, RegenerateConfig, Export, Back }

    private static readonly Dictionary<Action, string> Labels = new()
    {
        [Action.Deploy] = "Deploy the latest version (pull + build)",
        [Action.Rollback] = "Roll back to a previous release",
        [Action.Restart] = "Restart",
        [Action.Status] = "Status and logs",
        [Action.Env] = "Environment variables / secrets",
        [Action.Upload] = "Upload a local folder",
        [Action.Settings] = "Settings (project, runtime, environment, health check)",
        [Action.Domains] = "Domains (add, change, remove)",
        [Action.Access] = "Password protection",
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
            // Entries of the site's stack first, right after the everyday ones.
            var extra = SiteUis.For(site).Actions(site);
            var entries = Enum.GetValues<Action>().Select(a => (Label: a == Action.Access ? $"{Labels[a]}: {AccessUi.Describe(site)}" : Labels[a], Action: a, Extra: (SiteAction?)null)).ToList();
            entries.InsertRange((int)Action.Env, extra.Select(e => (e.ToString(), Action.Back, (SiteAction?)e)));
            var picked = Choose("Action", entries, e => e.Label);
            if (picked.Extra is { } special)
            {
                await ApplyChangeAsync(site, await special.RunAsync(new SiteUiContext(manager, services)));
                continue;
            }
            var action = picked.Action;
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
                    await StatusAsync(site);
                    break;
                case Action.Env: await EditEnvAsync(site); break;
                case Action.Upload: await UploadFolderUi.RunAsync(manager, site); break;
                case Action.Settings: await EditSettingsAsync(site); break;
                case Action.Domains: await DomainsAsync(site); break;
                case Action.Access: await AccessUi.RunAsync(manager, site); break;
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
                        await manager.ApplyNginxAsync(site);
                        await manager.ApplySettingsAsync(site);
                    });
                    break;
            }
        }
    }

    private async Task StatusAsync(SiteDefinition site)
    {
        string? unit = null;
        var units = SiteProviders.For(site).CanRun(site)
            ? SiteProviders.For(site).Units(site).SelectMany(u => u.Units).ToList() : [];
        if (units.Count > 1)
        {
            const string all = "All processes";
            var choice = Choose("Which process?", [all, .. units, Back]);
            if (choice == Back) return;
            if (choice != all) unit = choice;
        }
        AnsiConsole.WriteLine(await manager.StatusAsync(site, unit));
    }

    private async Task EditSettingsAsync(SiteDefinition site)
    {
        List<SiteAction> settings =
        [
            .. SiteUis.For(site).Settings(site),
            new("Persistent folders", _ => Task.FromResult(EditPersistentFolders(site)),
                site.PersistentFolders.Count == 0 ? "none" : string.Join(", ", site.PersistentFolders)),
            new("Ubuntu packages (e.g. ffmpeg)", _ => Task.FromResult(EditSystemPackages(site)), List(site.SystemPackages)),
            .. site.Database != DatabaseKind.PostgreSql ? [] : new SiteAction[]
            {
                new("PostgreSQL extensions (e.g. postgis)", _ => Task.FromResult(EditExtensions(site)), List(site.PostgresExtensions)),
            },
            new("Largest upload", _ =>
            {
                var current = site.MaxUploadMb == 0 ? UploadLimit.DefaultMb : site.MaxUploadMb;
                if (site.Kind == SiteKind.DotNet)
                    AnsiConsole.MarkupLine("[grey]This raises nginx's limit: raise Kestrel's MaxRequestBodySize in the app too.[/]");
                var picked = AskNumber("Largest file the site accepts (MB):", current, 1, UploadLimit.MaxMb);
                if (picked == current) return Task.FromResult(ChangeEffect.None);
                site.MaxUploadMb = picked == UploadLimit.DefaultMb ? 0 : picked;
                return Task.FromResult(ChangeEffect.Restart);
            }, $"{(site.MaxUploadMb == 0 ? UploadLimit.DefaultMb : site.MaxUploadMb)} MB"),
            new("Health check path", _ =>
            {
                site.HealthCheckPath = Ask("Health check path (e.g. / or /health):", site.HealthCheckPath,
                    v => v.StartsWith('/') && !v.Any(char.IsWhiteSpace), "Must start with '/'");
                return Task.FromResult(ChangeEffect.Save);
            }, site.HealthCheckPath),
            new("Releases to keep", _ =>
            {
                site.KeepReleases = AskNumber("Releases to keep:", site.KeepReleases, 2, 50);
                return Task.FromResult(ChangeEffect.Save);
            }, site.KeepReleases.ToString()),
            new(Back, _ => Task.FromResult(ChangeEffect.None)),
        ];
        var choice = Choose("Setting to change", settings);
        await ApplyChangeAsync(site, await choice.RunAsync(new SiteUiContext(manager, services)));
    }

    private static string List(List<string> values) => values.Count == 0 ? "none" : string.Join(", ", values);

    private static ChangeEffect EditSystemPackages(SiteDefinition site)
    {
        AnsiConsole.MarkupLine("[grey]Installed with apt at every deploy, if missing. Removing one from the list does not uninstall it.[/]");
        var packages = AskNames("Ubuntu packages", site.SystemPackages, Requirements.IsValidPackage);
        if (packages.SequenceEqual(site.SystemPackages)) { AnsiConsole.MarkupLine("Nothing changed."); return ChangeEffect.None; }
        site.SystemPackages = packages;
        return ChangeEffect.Deploy;
    }

    private static ChangeEffect EditExtensions(SiteDefinition site)
    {
        AnsiConsole.MarkupLine("[grey]Created at every deploy, if missing, before the migrations. The packages of postgis and vector " +
                               "are installed too. Removing one from the list does not drop it.[/]");
        var extensions = AskNames("PostgreSQL extensions", site.PostgresExtensions, Requirements.IsValidExtension);
        if (extensions.SequenceEqual(site.PostgresExtensions)) { AnsiConsole.MarkupLine("Nothing changed."); return ChangeEffect.None; }
        site.PostgresExtensions = extensions;
        return ChangeEffect.Deploy;
    }

    /// <summary>Asks for a list of names. Empty keeps the current one; "-" clears it.</summary>
    private static List<string> AskNames(string title, List<string> current, Func<string, bool> isValid)
    {
        var prompt = new TextPrompt<string>(current.Count == 0
                ? $"{title} (space separated, empty for none):"
                : $"{title} (space separated, empty to keep [bold]{Markup.Escape(string.Join(" ", current))}[/], - for none):")
            .AllowEmpty()
            .Validate(v => v.Trim() is "" or "-" || Requirements.Parse(v, isValid) is not null
                ? ValidationResult.Success()
                : ValidationResult.Error($"Names in lowercase letters, digits and punctuation, at most {Requirements.Max}"));
        var answer = AnsiConsole.Prompt(prompt).Trim();
        return answer switch
        {
            "" => current,
            "-" => [],
            _ => Requirements.Parse(answer, isValid)!,
        };
    }

    private static ChangeEffect EditPersistentFolders(SiteDefinition site)
    {
        var folders = AddSiteWizard.AskPersistentFolders(site);
        if (folders.SequenceEqual(site.PersistentFolders)) { AnsiConsole.MarkupLine("Nothing changed."); return ChangeEffect.None; }
        var removed = site.PersistentFolders.Except(folders).ToList();
        site.PersistentFolders = folders;
        if (removed.Count > 0)
            AnsiConsole.MarkupLine($"[yellow]No longer persistent: {Markup.Escape(string.Join(", ", removed))}. " +
                                   $"Their content stays in {Markup.Escape(site.SharedPath)} until you delete it.[/]");
        AnsiConsole.MarkupLine("[grey]Takes effect with the next deploy.[/]");
        return ChangeEffect.Deploy;
    }

    /// <summary>Saves a changed manifest and does what the change needs to take effect.</summary>
    private async Task ApplyChangeAsync(SiteDefinition site, ChangeEffect effect)
    {
        if (effect == ChangeEffect.None) return;

        var provider = SiteProviders.For(site);
        var problems = provider.Validate(site).ToList();
        if (problems.Count > 0)
        {
            foreach (var p in problems) AnsiConsole.MarkupLine($"[red]✘ {Markup.Escape(p)}[/]");
            AnsiConsole.MarkupLine("[yellow]Not saved.[/]");
            return;
        }

        var previous = await registry.GetAsync(site.Name) ?? site;
        var running = provider.CanRun(site);
        if (effect == ChangeEffect.DeployNow && running &&
            !AnsiConsole.Confirm("This change goes live together with a deploy. Deploy now? (no = discard the change)", true))
        {
            AnsiConsole.MarkupLine("[yellow]Discarded.[/]");
            return;
        }

        await registry.AssignPortsAsync(site, keepExisting: true); // a new process may need one
        await registry.SaveAsync(site);
        AnsiConsole.MarkupLine("[green]Saved.[/]");
        if (effect == ChangeEffect.Save) return;

        if (effect == ChangeEffect.Restart && running)
        {
            if (!await UiHelpers.RunAsync("Updating the services", async () =>
                {
                    await manager.ApplySettingsAsync(site);
                    await ApplyNginxIfChangedAsync(previous, site);
                })) return;
        }
        else if (effect == ChangeEffect.DeployNow && running)
        {
            if (!await DeployAsync(site) && site.CurrentRelease == previous.CurrentRelease)
            {
                await UiHelpers.RunAsync("Back to the previous settings", () => manager.RevertSettingsAsync(previous));
                return;
            }
            await UiHelpers.RunAsync("nginx", () => ApplyNginxIfChangedAsync(previous, site));
        }
        else if (AnsiConsole.Confirm("Deploy now?"))
        {
            await DeployAsync(site);
        }
    }

    private async Task ApplyNginxIfChangedAsync(SiteDefinition previous, SiteDefinition site)
    {
        if (NginxSiteTemplate.Render(previous) != NginxSiteTemplate.Render(site)) await manager.ApplyNginxAsync(site);
    }

    /// <summary>
    /// Deploys; if the app failed because it writes inside its release folder, offers to make that folder
    /// persistent and deploy again.
    /// </summary>
    private async Task<bool> DeployAsync(SiteDefinition site)
    {
        string? failure = null;
        var ok = await UiHelpers.RunAsync($"Deploy {site.Name}", async () =>
        {
            try { await manager.DeployAsync(site); }
            catch (RemoteCommandException ex) { failure = ex.Result.Output; throw; }
        });
        if (ok || failure is null || PersistentFolderHint.Detect(failure) is not { } folder) return ok;

        var folders = site.PersistentFolders.Append(folder).Distinct().ToList();
        if (site.PersistentFolders.Contains(folder) || folders.Count > PersistentFolder.Max || PersistentFolder.Overlap(folders) ||
            PersistentFolder.Clash(SiteProviders.For(site).BuiltInPersistentFolders, folders)) return false;
        if (!AnsiConsole.Confirm($"Make {Markup.Escape(folder)} a persistent folder and deploy again?", true)) return false;

        site.PersistentFolders = folders;
        await registry.SaveAsync(site);
        return await UiHelpers.RunAsync($"Deploy {site.Name}", () => manager.DeployAsync(site));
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

        var use = SiteProviders.For(site).AddressUse(site);
        var updated = await UiHelpers.RunAsync("Updating the domains", async () =>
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
            if (reissue) await manager.IssueCertificateAsync(site); // also updates the variables
            else if (use != AddressUse.None) await manager.ApplySettingsAsync(site);
        });
        if (updated && old[0] != domains[0]) await OfferDeployForAddressAsync(site);
    }

    /// <summary>When the public address is compiled into the assets, only a deploy updates it.</summary>
    private async Task OfferDeployForAddressAsync(SiteDefinition site)
    {
        if (SiteProviders.For(site).AddressUse(site) != AddressUse.Build || site.CurrentRelease is null) return;
        AnsiConsole.MarkupLine("[yellow]The address for WebSocket connections is compiled into the assets: until the next deploy browsers use the old one.[/]");
        if (AnsiConsole.Confirm("Deploy now?", true)) await DeployAsync(site);
    }

    private async Task HttpsAsync(SiteDefinition site)
    {
        var alreadyRequested = site.EnableHttps;
        site.EnableHttps = true;
        site.LetsEncryptEmail = Ask("Email for Let's Encrypt:", site.LetsEncryptEmail, v => v.Contains('@'), "Invalid email");
        if (!AnsiConsole.Confirm("Do you accept the Let's Encrypt terms of service (https://letsencrypt.org/repository/)?", false)) return;
        if (await UiHelpers.RunAsync("HTTPS certificate", () => manager.IssueCertificateAsync(site)) && !alreadyRequested)
            await OfferDeployForAddressAsync(site);
    }

    private async Task EditEnvAsync(SiteDefinition site)
    {
        const string add = "+ Add / change", remove = "- Remove", save = "Save and restart";
        var ui = SiteUis.For(site);
        var env = await manager.ReadEnvAsync(site);
        var original = env.ToDictionary();
        var changed = false;
        while (true)
        {
            var defaults = ui.DefaultVariables(site).Where(d => !env.ContainsKey(d.Key)).ToList();
            var appKeys = env.Keys.Any(k => ui.ToAppKey(k) is not null);
            var table = new Table().Border(TableBorder.Simple).AddColumn("Variable");
            if (appKeys) table.AddColumn("Key in the app");
            table.AddColumn("Value");
            foreach (var (k, v) in env)
            {
                if (appKeys) table.AddRow(Markup.Escape(k), $"[grey]{Markup.Escape(ui.ToAppKey(k) ?? "")}[/]", Mask(v));
                else table.AddRow(Markup.Escape(k), Mask(v));
            }
            foreach (var (k, v) in defaults) table.AddRow($"[grey]{Markup.Escape(k)}[/]", $"[grey]{Markup.Escape(v)} (automatic)[/]");
            AnsiConsole.Write(table);
            AnsiConsole.MarkupLine($"[grey]{Markup.Escape(ui.EnvHelp)}[/]");

            var choice = Choose("Environment variables", new[] { add, remove, save, Back });
            if (choice == Back)
            {
                if (!changed || AnsiConsole.Confirm("Discard the changes?", false)) return;
                continue;
            }
            if (choice == add)
            {
                var key = ui.ToEnvKey(Ask("Key:",
                    validate: k => Shell.EnvKeyRegex().IsMatch(ui.ToEnvKey(k)),
                    error: "Letters, digits and '_'; must start with a letter"));
                if (ui.ToAppKey(key) is { } appKey)
                    AnsiConsole.MarkupLine($"[grey]Variable: {Markup.Escape(key)} → in the app: {Markup.Escape(appKey)}[/]");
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
                var saved = await UiHelpers.RunAsync("Saving the variables", async () =>
                {
                    SiteProviders.For(site).EnsureSecrets(site, env); // never without the ones the app needs to start
                    await manager.WriteEnvAsync(site, env);
                    await manager.RestartAsync(site);
                });
                var compiled = env.Keys.Union(original.Keys).Where(ui.NeedsDeploy)
                    .Where(k => env.GetValueOrDefault(k) != original.GetValueOrDefault(k)).ToList();
                if (saved && compiled.Count > 0 && site.CurrentRelease is not null &&
                    AnsiConsole.Confirm($"{Markup.Escape(string.Join(", ", compiled))}: also compiled into the assets, so a deploy is needed. Deploy now?", true))
                    await DeployAsync(site);
                return;
            }
        }
    }

    private static string Mask(string v) => v.Length <= 4 ? "****" : Markup.Escape(v[..2]) + "…" + $"[grey]({v.Length} chars)[/]";
}
