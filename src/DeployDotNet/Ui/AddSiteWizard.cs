using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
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

        var existing = (await registry.ListAsync()).Select(s => s.Name).ToHashSet();

        var name = Ask("Site name (slug, e.g. [italic]shop[/]):",
            validate: v => Shell.SlugRegex().IsMatch(v) && !existing.Contains(v),
            error: "3-30 characters: lowercase letters, digits, '-' (not already used)");

        var domains = Ask("Domains (separated by spaces or commas):",
                validate: v => ParseDomains(v).Count > 0 && ParseDomains(v).All(d => Shell.DomainRegex().IsMatch(d)),
                error: "Enter at least one valid domain")
            .Pipe(ParseDomains);

        var repo = Ask("Git repository (e.g. git@github.com:org/repo.git):",
            validate: SiteTransfer.IsValidRepositoryUrl,
            error: "SSH (git@... or ssh://...) or HTTPS URL");
        var branch = Ask("Branch:", "main");
        var project = Ask("Path of the .csproj in the repo (e.g. src/Web/Web.csproj):",
            validate: IsValidProjectPath,
            error: "Relative path of a .csproj file (e.g. src/Web/Web.csproj)");
        var channel = Choose(".NET SDK", ServerProvisioner.SupportedChannels);
        var environment = Ask("ASPNETCORE_ENVIRONMENT:", "Production");
        var persistent = AskPersistentFolders([]);

        var (db, useRedis) = await ChooseServicesAsync();
        string? dbName = null, dbUser = null;
        if (db != DatabaseKind.None)
        {
            var slug = name.Replace('-', '_');
            dbName = Ask("Database name:", slug, v => Shell.SlugRegex().IsMatch(v.Replace('_', '-')), "Lowercase letters, digits, '_'");
            dbUser = Ask("Database user:", slug, v => Shell.SlugRegex().IsMatch(v.Replace('_', '-')), "Lowercase letters, digits, '_'");
        }

        var https = AnsiConsole.Confirm("Enable HTTPS with Let's Encrypt? (DNS must already point to the server)", true);
        string? email = null;
        if (https)
        {
            email = Ask("Email for Let's Encrypt:", validate: v => v.Contains('@'), error: "Invalid email");
            if (!AnsiConsole.Confirm("Do you accept the Let's Encrypt terms of service (https://letsencrypt.org/repository/)?", false))
            {
                https = false;
                AnsiConsole.MarkupLine("[yellow]HTTPS disabled: you can enable it later.[/]");
            }
        }

        var site = new SiteDefinition
        {
            Name = name,
            Domains = domains,
            RepositoryUrl = repo,
            Branch = branch,
            ProjectPath = project,
            DotnetChannel = channel,
            AspNetCoreEnvironment = environment,
            PersistentFolders = persistent,
            Database = db,
            DatabaseName = dbName,
            DatabaseUser = dbUser,
            UseRedis = useRedis,
            EnableHttps = https,
            LetsEncryptEmail = email,
            InternalPort = await registry.AllocatePortAsync(),
        };

        AnsiConsole.Write(new Panel(Summary(site)).Header("Summary").Border(BoxBorder.Rounded));
        if (!AnsiConsole.Confirm("Create the site?")) return;

        var manager = new SiteManager(host, registry);
        // The server clones with a key of its own for this site: it must be on GitHub first.
        if (!await DeployKeyUi.PrepareForCreateAsync(manager, site, host.Profile.Name))
        {
            AnsiConsole.MarkupLine("[yellow]Creation cancelled.[/]");
            return;
        }
        await UiHelpers.RunAsync($"Creating {site.Name}", () => manager.CreateAsync(site));
    }

    /// <summary>
    /// Offers the databases installed on the server (or installs one on the spot) and Redis.
    /// </summary>
    private async Task<(DatabaseKind Db, bool Redis)> ChooseServicesAsync()
    {
        var services = new ServiceManager(host, registry);
        var states = await services.StatusAsync();
        var menu = new ServicesMenu(services);

        const string none = "None";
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
            AnsiConsole.MarkupLine("[yellow]Database not installed: choose another one or 'None'.[/]");
        }

        var redis = states.First(s => s.Kind == ServiceKind.Redis);
        bool useRedis;
        if (redis.Installed)
        {
            useRedis = AnsiConsole.Confirm($"Connect Redis {Markup.Escape(redis.Version ?? "")}? (adds ConnectionStrings:Redis)", false);
        }
        else
        {
            useRedis = AnsiConsole.Confirm("Does the site need Redis? (not installed: it will be installed now)", false)
                       && await menu.InstallAsync(states, ServiceKind.Redis);
        }
        return (db, useRedis);
    }

    public static bool IsValidProjectPath(string v) =>
        v.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
        && Path.GetFileName(v).Length > ".csproj".Length
        && !v.StartsWith('/') && !v.Contains("..") && !v.Contains('\\');

    internal static List<string> ParseDomains(string value) =>
        value.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.ToLowerInvariant()).Distinct().ToList();

    /// <summary>Asks for the folders the app writes to. Empty keeps the current list; "-" clears it.</summary>
    internal static List<string> AskPersistentFolders(List<string> current)
    {
        AnsiConsole.MarkupLine("[grey]Folders the app writes to (e.g. App_Data for SQLite, wwwroot/uploads), relative to the app. " +
                               "Releases are read-only: these are kept in the shared folder and survive deploys.[/]");
        var prompt = new TextPrompt<string>(current.Count == 0
                ? "Persistent folders (space separated, empty for none):"
                : $"Persistent folders (space separated, empty to keep [bold]{Markup.Escape(string.Join(" ", current))}[/], - for none):")
            .AllowEmpty()
            .Validate(v => v.Trim() is "" or "-" || PersistentFolder.Parse(v) is not null
                ? ValidationResult.Success()
                : ValidationResult.Error($"Relative folder names (no '..', no nested duplicates), at most {PersistentFolder.Max}"));
        var answer = AnsiConsole.Prompt(prompt).Trim();
        return answer switch
        {
            "" => current,
            "-" => [],
            _ => PersistentFolder.Parse(answer)!,
        };
    }

    internal static string Summary(SiteDefinition s) => Markup.Escape($"""
        Name:        {s.Name}
        Domains:     {string.Join(", ", s.Domains)}
        Repository:  {s.RepositoryUrl} ({s.Branch})
        Project:     {s.ProjectPath}
        .NET:        {s.DotnetChannel}   Environment: {s.AspNetCoreEnvironment}
        Port:        127.0.0.1:{s.InternalPort}
        Persistent:  {(s.PersistentFolders.Count == 0 ? "none" : string.Join(", ", s.PersistentFolders) + $" (in {s.SharedPath})")}
        Database:    {s.Database}{(s.Database == DatabaseKind.None ? "" : $" ({s.DatabaseName} / {s.DatabaseUser})")}
        Redis:       {(s.UseRedis ? "yes" : "no")}
        HTTPS:       {(s.EnableHttps ? "yes" : "no")}
        Deploy key:  {(SiteManager.NeedsDeployKey(s) ? "yes, generated for this site (to be added on GitHub)" : "no (HTTPS repository)")}
        Paths:       {s.Root}, service {s.ServiceName}
        """);
}

internal static class PipeExtensions
{
    public static TOut Pipe<TIn, TOut>(this TIn value, Func<TIn, TOut> f) => f(value);
}
