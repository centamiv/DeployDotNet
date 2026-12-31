using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Providers;
using DeployDotNet.Services;
using Spectre.Console;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

public sealed class AddSiteWizard(RemoteHost host, SiteRegistry registry)
{
    public async Task RunAsync()
    {
        Header("Add site");
        const string scratch = "Set up a new site", fromFile = "Restore from an export file";
        if (Choose("How do you want to create the site?", [scratch, fromFile, Back]) is var how && how != scratch)
        {
            if (how == fromFile) await new ImportSitesUi(host, registry).RunAsync();
            return;
        }

        var kind = SiteProviders.All.Count == 1 ? SiteProviders.All[0].Kind
            : Choose("What is the site built with?", SiteProviders.All, p => p.DisplayName).Kind;
        var ui = SiteUis.For(kind);

        var sites = await registry.ListAsync();
        var existing = sites.Select(s => s.Name).ToHashSet();
        var owner = ChooseOwner(sites.Where(s => s.Kind == kind && s.SharesWith is null && s.CurrentRelease is not null).ToList());

        var name = Ask("Site name (slug, e.g. [italic]shop[/]):",
            validate: v => Shell.SlugRegex().IsMatch(v) && !existing.Contains(v),
            error: "3-30 characters: lowercase letters, digits, '-' (not already used)");

        var domains = Ask("Domains (separated by spaces or commas):",
                validate: v => ParseDomains(v).Count > 0 && ParseDomains(v).All(d => Shell.DomainRegex().IsMatch(d)),
                error: "Enter at least one valid domain")
            .Pipe(ParseDomains);

        var repo = Ask("Git repository (e.g. git@github.com:org/repo.git):",
            owner?.RepositoryUrl,
            SiteTransfer.IsValidRepositoryUrl,
            error: "SSH (git@... or ssh://...) or HTTPS URL");
        var branch = Ask("Branch:", owner?.Branch ?? "main");
        var site = new SiteDefinition
        {
            Name = name,
            Kind = kind,
            SharesWith = owner?.Name,
            Domains = domains,
            RepositoryUrl = repo,
            Branch = branch,
            ProjectPath = "",
            HealthCheckPath = ui.DefaultHealthPath,
        };
        ui.AskProject(site);
        site.PersistentFolders = AskPersistentFolders(site);
        if ((await RuntimeUi.EnsureAsync(host, [site])).Count > 0)
        {
            AnsiConsole.MarkupLine("[yellow]The site cannot be built without its runtime: creation cancelled.[/]");
            return;
        }

        var (db, useRedis) = owner is null ? await ChooseServicesAsync(ui) : (owner.Database, owner.UseRedis);
        string? dbName = owner?.DatabaseName, dbUser = owner?.DatabaseUser;
        if (owner is null && db != DatabaseKind.None)
        {
            var slug = name.Replace('-', '_');
            dbName = Ask("Database name:", slug, v => Shell.SlugRegex().IsMatch(v.Replace('_', '-')), "Lowercase letters, digits, '_'");
            dbUser = Ask("Database user:", slug, v => Shell.SlugRegex().IsMatch(v.Replace('_', '-')), "Lowercase letters, digits, '_'");
        }

        var https = AnsiConsole.Confirm("Enable HTTPS with Let's Encrypt? (DNS must already point to the server)", true);
        string? email = null;
        if (https)
        {
            email = Ask("Email for Let's Encrypt:", owner?.LetsEncryptEmail, validate: v => v.Contains('@'), error: "Invalid email");
            if (!AnsiConsole.Confirm("Do you accept the Let's Encrypt terms of service (https://letsencrypt.org/repository/)?", false))
            {
                https = false;
                AnsiConsole.MarkupLine("[yellow]HTTPS disabled: you can enable it later.[/]");
            }
        }

        string? accessPassword = null;
        if (AnsiConsole.Confirm("Protect the site with a username and password? (e.g. staging)", false))
        {
            if (!https) AnsiConsole.MarkupLine("[yellow]Without HTTPS the password travels in clear text.[/]");
            accessPassword = AccessUi.AskNew(site);
        }

        site.Database = db;
        site.DatabaseName = dbName;
        site.DatabaseUser = dbUser;
        site.UseRedis = useRedis;
        site.EnableHttps = https;
        site.LetsEncryptEmail = email;
        var environment = new Dictionary<string, string>();
        await ui.AskFeaturesAsync(site, environment, new ServiceManager(host, registry));
        await registry.AssignPortsAsync(site);

        AnsiConsole.Write(new Panel(Summary(site)).Header("Summary").Border(BoxBorder.Rounded));
        if (!AnsiConsole.Confirm("Create the site?")) return;

        var manager = new SiteManager(host, registry);
        // The server clones with a key of its own for this site: it must be on GitHub first.
        if (!await DeployKeyUi.PrepareForCreateAsync(manager, site, host.Profile.Name))
        {
            AnsiConsole.MarkupLine("[yellow]Creation cancelled.[/]");
            return;
        }
        await UiHelpers.RunAsync($"Creating {site.Name}", async () =>
        {
            if (accessPassword is not null) await manager.WriteAccessFileAsync(site, accessPassword);
            await manager.CreateAsync(site, environment);
        });
    }

    /// <summary>For a second app of the same project: the site whose data it uses. Null for a site of its own.</summary>
    private static SiteDefinition? ChooseOwner(List<SiteDefinition> candidates)
    {
        if (candidates.Count == 0) return null;
        AnsiConsole.MarkupLine("[grey]A second app of the same project (e.g. a back office in the same repository) can use the database, " +
                               "the uploaded files and the encryption key of the first one.[/]");
        const string own = "No, it has its own data";
        var choice = Choose("Does it use the data of another site?", candidates.Select(s => s.Name).Prepend(own));
        return candidates.FirstOrDefault(s => s.Name == choice);
    }

    /// <summary>
    /// Offers the databases installed on the server (or installs one on the spot) and Redis.
    /// </summary>
    private async Task<(DatabaseKind Db, bool Redis)> ChooseServicesAsync(ISiteUi ui)
    {
        var services = new ServiceManager(host, registry);
        var states = await services.StatusAsync();
        var menu = new ServicesMenu(services);

        const string none = "None (or SQLite)";
        var options = new List<(string Label, ServiceKind? Kind, bool Installed)> { (none, null, true) };
        foreach (var s in states.Where(s => ServiceManager.AsDatabase(s.Kind) is not null))
        {
            var name = ServiceManager.DisplayName(s.Kind);
            options.Add(s.Installed
                ? ($"{name} {s.Version}", s.Kind, true)
                : ($"{name} (not installed: install it now)", s.Kind, false));
        }

        var db = DatabaseKind.None;
        while (true)
        {
            var picked = options[options.Select(o => o.Label).ToList()
                .IndexOf(Choose("Database", options.Select(o => o.Label)))];
            if (picked.Kind is null) break;
            if (picked.Installed || await menu.InstallAsync(states, picked.Kind))
            {
                db = ServiceManager.AsDatabase(picked.Kind.Value)!.Value;
                break;
            }
            AnsiConsole.MarkupLine("[yellow]Database not installed: choose another one or none.[/]");
        }

        var redis = states.First(s => s.Kind == ServiceKind.Redis);
        bool useRedis;
        if (redis.Installed)
        {
            useRedis = AnsiConsole.Confirm($"Connect Redis {Markup.Escape(redis.Version ?? "")}? ({ui.RedisHint})", false);
        }
        else
        {
            useRedis = AnsiConsole.Confirm("Does the site need Redis? (not installed: it will be installed now)", false)
                       && await menu.InstallAsync(states, ServiceKind.Redis);
        }
        return (db, useRedis);
    }

    internal static List<string> ParseDomains(string value) =>
        value.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.ToLowerInvariant()).Distinct().ToList();

    /// <summary>Asks for the folders the app writes to. Empty keeps the current list; "-" clears it.</summary>
    internal static List<string> AskPersistentFolders(SiteDefinition site)
    {
        var current = site.PersistentFolders;
        var ui = SiteUis.For(site);
        var builtIn = SiteProviders.For(site).BuiltInPersistentFolders;
        AnsiConsole.MarkupLine($"[grey]{Markup.Escape(ui.PersistentFoldersHelp)} " +
                               "Releases are read-only: these are kept in the shared folder and survive deploys.[/]");
        var prompt = new TextPrompt<string>(current.Count == 0
                ? "Persistent folders (space separated, empty for none):"
                : $"Persistent folders (space separated, empty to keep [bold]{Markup.Escape(string.Join(" ", current))}[/], - for none):")
            .AllowEmpty()
            .Validate(v => v.Trim() is "" or "-" || PersistentFolder.Parse(v) is { } list && !PersistentFolder.Clash(builtIn, list)
                ? ValidationResult.Success()
                : ValidationResult.Error($"Relative folder names (no '..', no nested duplicates{(builtIn.Count > 0 ? $", nothing in {string.Join(", ", builtIn)}" : "")}), at most {PersistentFolder.Max}"));
        var answer = AnsiConsole.Prompt(prompt).Trim();
        return answer switch
        {
            "" => current,
            "-" => [],
            _ => PersistentFolder.Parse(answer)!,
        };
    }

    internal static string Summary(SiteDefinition s)
    {
        List<(string Label, string Value)> lines =
        [
            ("Name", s.Name),
            ("Type", SiteProviders.For(s).DisplayName),
            ("Domains", string.Join(", ", s.Domains)),
            ("Repository", $"{s.RepositoryUrl} ({s.Branch})"),
            .. SiteUis.For(s).Summary(s),
            ("Port", $"127.0.0.1:{string.Join(", ", s.UsedPorts)}"),
            ("Persistent", s.PersistentFolders.Count == 0 && SiteProviders.For(s).BuiltInPersistentFolders.Count == 0
                ? "none"
                : string.Join(", ", SiteProviders.For(s).BuiltInPersistentFolders.Concat(s.PersistentFolders)) + $" (in {s.SharedPath})"),
            .. s.SharesWith is null ? [] : new[] { ("Data", $"database, files and key of {s.SharesWith}") },
            ("Database", s.Database != DatabaseKind.None ? $"{s.Database} ({s.DatabaseName} / {s.DatabaseUser})" : SiteUis.For(s).WithoutDatabase(s)),
            ("Redis", s.UseRedis ? "yes" : "no"),
            .. s.SystemPackages.Count == 0 ? [] : new[] { ("Packages", string.Join(", ", s.SystemPackages)) },
            .. s.PostgresExtensions.Count == 0 ? [] : new[] { ("Extensions", string.Join(", ", s.PostgresExtensions)) },
            .. s.MaxUploadMb == 0 ? [] : new[] { ("Upload", $"up to {s.MaxUploadMb} MB") },
            ("HTTPS", s.EnableHttps ? "yes" : "no"),
            ("Password", s.Access is null ? "no" : AccessUi.Describe(s)),
            ("Deploy key", SiteManager.NeedsDeployKey(s) ? "yes, generated for this site (to be added on GitHub)" : "no (HTTPS repository)"),
            ("Paths", $"{s.Root}, service {s.ServiceName}"),
        ];
        return Markup.Escape(string.Join('\n', lines.Select(l => $"{l.Label + ":",-13}{l.Value}")));
    }
}

internal static class PipeExtensions
{
    public static TOut Pipe<TIn, TOut>(this TIn value, Func<TIn, TOut> f) => f(value);
}
