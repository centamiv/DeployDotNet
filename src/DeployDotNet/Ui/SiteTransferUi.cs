using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Providers;
using DeployDotNet.Services;
using Spectre.Console;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

/// <summary>Saves the configuration of one or more sites to a local JSON file.</summary>
public static class ExportSitesUi
{
    public static async Task RunAsync(SiteManager manager, IReadOnlyList<SiteDefinition> sites, RemoteHost host, string fileLabel)
    {
        Header(sites.Count == 1 ? $"Export {sites[0].Name}" : $"Export {sites.Count} sites");
        AnsiConsole.MarkupLine("The file holds the configuration of the sites, to restore them on this server or on another one. " +
                               "It does [bold]not[/] hold database data, deploy keys (each server generates new ones) " +
                               "or the database, Redis and password protection credentials (they are recreated on restore).");
        var includeEnv = AnsiConsole.Confirm(
            "Include environment variables and secrets? [yellow](they are stored in clear text)[/]", true);

        string path;
        while (true)
        {
            path = SiteTransfer.NormalizePath(Ask("Save to:", SiteTransfer.DefaultPath(fileLabel)));
            if (Directory.Exists(path)) { AnsiConsole.MarkupLine("[yellow]That is a folder: enter a file name.[/]"); continue; }
            if (!File.Exists(path) || AnsiConsole.Confirm($"{Markup.Escape(path)} already exists. Overwrite it?", false)) break;
        }

        var ok = await UiHelpers.RunAsync("Export", async () =>
        {
            var file = await SiteTransfer.ExportAsync(manager, sites, includeEnv, $"{host.Profile.Name} ({host.Profile.Host})");
            try
            {
                SiteTransfer.Save(file, path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"Cannot write {path}: {ex.Message}");
            }
        });
        if (!ok) return;

        AnsiConsole.MarkupLine($"Saved: [bold]{Markup.Escape(path)}[/] ({string.Join(", ", sites.Select(s => Markup.Escape(s.Name)))})");
        if (includeEnv)
            AnsiConsole.MarkupLine("[yellow]The file holds secrets in clear text: only your user can read it, keep it somewhere safe.[/]");
        if (sites.Any(s => s.Database != DatabaseKind.None))
            AnsiConsole.MarkupLine("[grey]Database data is not in the file: move it with a dump (pg_dump, mariadb-dump, SQL Server backup).[/]");
        var folders = sites.Where(s => s.PersistentFolders.Count > 0 || SiteProviders.For(s).BuiltInPersistentFolders.Count > 0).ToList();
        if (folders.Count > 0)
            AnsiConsole.MarkupLine($"[grey]Neither are the files of the persistent folders: copy {Markup.Escape(string.Join(", ", folders.Select(s => s.SharedPath)))} from the server.[/]");
    }
}

/// <summary>
/// Restores sites from an export file: on the same server (after a removal) or on another one.
/// Each site goes through the normal creation (database, deploy key, clone, build).
/// </summary>
public sealed class ImportSitesUi(RemoteHost host, SiteRegistry registry)
{
    private const string NotIncluded = "not included";

    public async Task RunAsync()
    {
        Header("Restore sites from a file");
        var file = AskFile();
        if (file is null) return;

        AnsiConsole.MarkupLine($"[grey]Exported on {file.ExportedAt.ToLocalTime():g} from {Markup.Escape(file.Server ?? "?")} " +
                               $"(DeployDotNet {Markup.Escape(file.ToolVersion ?? "?")}).[/]");
        var existing = (await registry.ListAsync()).Select(s => s.Name).ToHashSet();
        ShowTable(file, existing);

        var selected = Select(file);
        if (selected.Count == 0) { AnsiConsole.MarkupLine("[yellow]No site selected.[/]"); return; }

        selected = await EnsureServicesAsync(selected);
        selected = await EnsureRuntimesAsync(selected);
        if (selected.Count == 0) return;
        var sites = selected.Select(e => (Site: SiteTransfer.ForImport(e.Site), e.Environment))
            .OrderBy(s => s.Site.SharesWith is not null).ToList(); // after the sites whose data they use
        AcceptLetsEncryptTerms(sites.Select(s => s.Site).ToList());

        var manager = new SiteManager(host, registry);
        var results = new List<(string Name, string Outcome)>();
        foreach (var (site, env) in sites)
        {
            var exportedName = site.Name;
            if (!await ReviewAsync(site, env))
            {
                results.Add((site.Name, "[grey]skipped[/]"));
                continue;
            }
            foreach (var (other, _) in sites.Where(s => s.Site.SharesWith == exportedName)) other.SharesWith = site.Name;
            if (!await DeployKeyUi.PrepareForCreateAsync(manager, site, host.Profile.Name))
            {
                results.Add((site.Name, "[yellow]cancelled (deploy key)[/]"));
                continue;
            }
            string? accessPassword = null;
            if (site.Access is not null)
            {
                AnsiConsole.MarkupLine($"{Markup.Escape(site.Name)} is password protected (user [bold]{Markup.Escape(site.Access.User)}[/]): the file does not hold the password, choose one.");
                accessPassword = AccessUi.AskPassword();
            }
            var ok = await UiHelpers.RunAsync($"Restoring {site.Name}", async () =>
            {
                if (accessPassword is not null) await manager.WriteAccessFileAsync(site, accessPassword);
                await manager.CreateAsync(site, env);
            });
            results.Add((site.Name, ok ? "[green]restored[/]" : "[red]error: see above[/]"));
        }

        AnsiConsole.WriteLine();
        var table = new Table().Border(TableBorder.Rounded).AddColumns("Site", "Result");
        foreach (var (name, outcome) in results) table.AddRow(Markup.Escape(name), outcome);
        AnsiConsole.Write(table);
        if (results.Any(r => r.Outcome.Contains("error")))
            AnsiConsole.MarkupLine("[grey]A site with an error stays registered: fix it from 'Manage site' and run Deploy again.[/]");
    }

    private static SiteExportFile? AskFile()
    {
        while (true)
        {
            var input = Ask("Export file (you can drag it here; empty to go back):", "");
            if (input.Length == 0) return null;
            try
            {
                return SiteTransfer.Load(SiteTransfer.NormalizePath(input));
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                AnsiConsole.MarkupLine($"[red]✘ {Markup.Escape(ex.Message)}[/]");
            }
        }
    }

    private static void ShowTable(SiteExportFile file, HashSet<string> existing)
    {
        var table = new Table().Border(TableBorder.Rounded)
            .AddColumns("Site", "Domains", "Repository", "Type", "DB", "Redis", "HTTPS", "Variables", "On this server");
        foreach (var e in file.Sites)
        {
            var s = e.Site;
            table.AddRow(
                Markup.Escape(s.Name),
                Markup.Escape(string.Join(", ", s.Domains)),
                Markup.Escape($"{s.RepositoryUrl} ({s.Branch})"),
                Markup.Escape(SiteProviders.For(s).Describe(s)),
                s.Database == DatabaseKind.None ? "-" : s.Database.ToString(),
                s.UseRedis ? "yes" : "-",
                s.EnableHttps ? "yes" : "no",
                e.Environment is null ? NotIncluded : e.Environment.Count.ToString(),
                existing.Contains(s.Name) ? "[yellow]already exists[/]" : "-");
        }
        AnsiConsole.Write(table);
    }

    private static List<ExportedSite> Select(SiteExportFile file)
    {
        if (file.Sites.Count == 1)
        {
            return AnsiConsole.Confirm($"Restore {Markup.Escape(file.Sites[0].Site.Name)}?", true) ? [file.Sites[0]] : [];
        }

        var prompt = new MultiSelectionPrompt<ExportedSite>()
            .Title("Which sites do you want to restore? ([grey]space to select, enter to confirm[/])")
            .NotRequired()
            .PageSize(15)
            .UseConverter(e => Markup.Escape($"{e.Site.Name}  ({string.Join(", ", e.Site.Domains)})"))
            .AddChoices(file.Sites);
        foreach (var e in file.Sites) prompt.Select(e);
        return AnsiConsole.Prompt(prompt);
    }

    /// <summary>Databases and Redis the selected sites need: offered for install, otherwise the site is left out.</summary>
    private async Task<List<ExportedSite>> EnsureServicesAsync(List<ExportedSite> selected)
    {
        var services = new ServiceManager(host, registry);
        var menu = new ServicesMenu(services);
        var states = await services.StatusAsync();

        var needed = selected.Where(e => e.Site.Database != DatabaseKind.None).Select(e => DatabaseService(e.Site.Database))
            .Concat(selected.Any(e => e.Site.UseRedis) ? [ServiceKind.Redis] : [])
            .Distinct().ToList();

        var missing = new List<ServiceKind>();
        foreach (var kind in needed.Where(k => !states.First(s => s.Kind == k).Installed))
        {
            var users = selected.Where(e => Uses(e.Site, kind)).Select(e => e.Site.Name);
            var name = ServiceManager.DisplayName(kind);
            AnsiConsole.MarkupLine($"[yellow]{name} is not installed on this server; it is needed by: {Markup.Escape(string.Join(", ", users))}.[/]");
            if (AnsiConsole.Confirm($"Install {name} now?", true) && await menu.InstallAsync(states, kind))
            {
                states = await services.StatusAsync();
                continue;
            }
            missing.Add(kind);
        }

        var skipped = selected.Where(e => missing.Any(k => Uses(e.Site, k))).ToList();
        foreach (var e in skipped)
            AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(e.Site.Name)} will not be restored: a service it uses is missing.[/]");
        return selected.Except(skipped).ToList();
    }

    private static ServiceKind DatabaseService(DatabaseKind db) =>
        Enum.GetValues<ServiceKind>().First(k => ServiceManager.AsDatabase(k) == db);

    private static bool Uses(SiteDefinition s, ServiceKind kind) =>
        kind == ServiceKind.Redis ? s.UseRedis : s.Database != DatabaseKind.None && DatabaseService(s.Database) == kind;

    /// <summary>The runtimes the selected sites build with: offered for install via provisioning.</summary>
    private async Task<List<ExportedSite>> EnsureRuntimesAsync(List<ExportedSite> selected)
    {
        var blocked = await RuntimeUi.EnsureAsync(host, selected.Select(e => e.Site).ToList());
        foreach (var name in blocked)
            AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(name)} will not be restored: its runtime is missing.[/]");
        return selected.Where(e => !blocked.Contains(e.Site.Name)).ToList();
    }

    private static void AcceptLetsEncryptTerms(List<SiteDefinition> sites)
    {
        var https = sites.Where(s => s.EnableHttps).ToList();
        if (https.Count == 0) return;
        if (AnsiConsole.Confirm(
                $"{https.Count} site(s) use HTTPS. Do you accept the Let's Encrypt terms of service (https://letsencrypt.org/repository/)?", true))
        {
            AnsiConsole.MarkupLine("[grey]The certificate is requested only if DNS already points to this server; otherwise the site stays on HTTP " +
                                   "and you enable it later from 'Enable / renew HTTPS'.[/]");
            return;
        }
        foreach (var s in https) s.EnableHttps = false;
        AnsiConsole.MarkupLine("[yellow]HTTPS disabled for the imported sites: you can enable it later.[/]");
    }

    /// <summary>
    /// Shows what will be created and resolves clashes with sites already on this server
    /// (name, domains, database). Returns false if the user skips the site.
    /// </summary>
    private async Task<bool> ReviewAsync(SiteDefinition site, IReadOnlyDictionary<string, string>? env)
    {
        const string restore = "Restore", rename = "Change the site name", domains = "Change the domains",
            database = "Change the database name and user", skip = "Skip this site";
        var originalName = site.Name;

        while (true)
        {
            var others = await registry.ListAsync();
            await registry.AssignPortsAsync(site);

            var problems = new List<string>();
            if (others.Any(o => o.Name == site.Name))
                problems.Add($"a site named {site.Name} already exists: change the name (or remove the existing site)");
            if (site.SharesWith is not null && others.All(o => o.Name != site.SharesWith))
                problems.Add($"it uses the data of {site.SharesWith}, which is not on this server: restore that site first");
            foreach (var o in others)
            {
                var shared = o.Domains.Intersect(site.Domains).ToList();
                if (shared.Count > 0) problems.Add($"{string.Join(", ", shared)} is already used by {o.Name}");
                if (site.SharesWith is null && site.Database != DatabaseKind.None && o.Database == site.Database &&
                    (o.DatabaseName == site.DatabaseName || o.DatabaseUser == site.DatabaseUser))
                    problems.Add($"database {site.DatabaseName} / user {site.DatabaseUser} is already used by {o.Name}");
            }

            Header($"Restore {originalName}");
            AnsiConsole.Write(new Panel(AddSiteWizard.Summary(site)).Header("Summary").Border(BoxBorder.Rounded));
            AnsiConsole.MarkupLine(env is null
                ? "Environment variables: [yellow]not included in the file[/] (add them later from 'Environment variables / secrets')."
                : $"Environment variables: {env.Count} from the file{(env.Count > 0 ? ": " + Markup.Escape(string.Join(", ", env.Keys.Select(k => SiteUis.For(site).ToAppKey(k) ?? k))) : "")}.");
            if (site.SharesWith is null && site.Database != DatabaseKind.None)
                AnsiConsole.MarkupLine($"[grey]Database: if {Markup.Escape(site.DatabaseName ?? "")} already exists on this server it is reused " +
                                       "(with a new password), otherwise it is created empty.[/]");
            foreach (var p in problems) AnsiConsole.MarkupLine($"[red]✘ {Markup.Escape(p)}[/]");

            var choices = new List<string>();
            if (problems.Count == 0) choices.Add(restore);
            choices.AddRange([rename, domains]);
            if (site.SharesWith is null && site.Database != DatabaseKind.None) choices.Add(database);
            choices.Add(skip);

            switch (Choose("Action", choices))
            {
                case restore: return true;
                case skip: return false;
                case rename:
                    var names = others.Select(o => o.Name).ToHashSet();
                    site.Name = Ask("New name (slug):", validate: v => Shell.SlugRegex().IsMatch(v) && !names.Contains(v),
                        error: "3-30 characters: lowercase letters, digits, '-' (not already used)");
                    break;
                case domains:
                    site.Domains = Ask("Domains (separated by spaces or commas):", string.Join(' ', site.Domains),
                            v => AddSiteWizard.ParseDomains(v) is { Count: > 0 } d && d.All(x => Shell.DomainRegex().IsMatch(x)),
                            "Enter at least one valid domain")
                        .Pipe(AddSiteWizard.ParseDomains);
                    break;
                case database:
                    site.DatabaseName = Ask("Database name:", site.Name.Replace('-', '_'), SiteTransfer.IsValidDbIdentifier, "Lowercase letters, digits, '_'");
                    site.DatabaseUser = Ask("Database user:", site.DatabaseName, SiteTransfer.IsValidDbIdentifier, "Lowercase letters, digits, '_'");
                    break;
            }
        }
    }
}
