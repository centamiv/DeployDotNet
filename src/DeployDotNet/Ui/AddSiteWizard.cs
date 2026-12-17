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
        Header("Aggiungi sito");
        var existing = (await registry.ListAsync()).Select(s => s.Name).ToHashSet();

        var name = Ask("Nome sito (slug, es. [italic]shop[/]):",
            validate: v => Shell.SlugRegex().IsMatch(v) && !existing.Contains(v),
            error: "3-30 caratteri: minuscole, cifre, '-' (non già esistente)");

        var domains = Ask("Domini (separati da spazio o virgola):",
                validate: v => ParseDomains(v).Count > 0 && ParseDomains(v).All(d => Shell.DomainRegex().IsMatch(d)),
                error: "Inserisci almeno un dominio valido")
            .Pipe(ParseDomains);

        var repo = Ask("Repository Git (es. git@github.com:org/repo.git):",
            validate: v => v.StartsWith("git@", StringComparison.Ordinal) || v.StartsWith("ssh://", StringComparison.Ordinal)
                           || v.StartsWith("https://", StringComparison.Ordinal),
            error: "URL SSH (git@... o ssh://...) o HTTPS");
        var branch = Ask("Branch:", "main");
        var project = Ask("Percorso del .csproj nel repo (es. src/Web/Web.csproj):",
            validate: IsValidProjectPath,
            error: "Percorso relativo a un file .csproj (es. src/Web/Web.csproj)");
        var channel = Choose(".NET SDK", ServerProvisioner.SupportedChannels);
        var environment = Ask("ASPNETCORE_ENVIRONMENT:", "Production");

        var (db, useRedis) = await ChooseServicesAsync();
        string? dbName = null, dbUser = null;
        if (db != DatabaseKind.None)
        {
            var slug = name.Replace('-', '_');
            dbName = Ask("Nome database:", slug, v => Shell.SlugRegex().IsMatch(v.Replace('_', '-')), "Minuscole, cifre, '_'");
            dbUser = Ask("Utente database:", slug, v => Shell.SlugRegex().IsMatch(v.Replace('_', '-')), "Minuscole, cifre, '_'");
        }

        var https = AnsiConsole.Confirm("Abilitare HTTPS con Let's Encrypt? (i DNS devono già puntare al server)", true);
        string? email = null;
        if (https)
        {
            email = Ask("Email per Let's Encrypt:", validate: v => v.Contains('@'), error: "Email non valida");
            if (!AnsiConsole.Confirm("Accetti i termini di servizio di Let's Encrypt (https://letsencrypt.org/repository/)?", false))
            {
                https = false;
                AnsiConsole.MarkupLine("[yellow]HTTPS disabilitato: potrai abilitarlo in seguito.[/]");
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
            Database = db,
            DatabaseName = dbName,
            DatabaseUser = dbUser,
            UseRedis = useRedis,
            EnableHttps = https,
            LetsEncryptEmail = email,
            InternalPort = await registry.AllocatePortAsync(),
        };

        AnsiConsole.Write(new Panel(Summary(site)).Header("Riepilogo").Border(BoxBorder.Rounded));
        if (!AnsiConsole.Confirm("Creo il sito?")) return;

        var manager = new SiteManager(host, registry);
        if (SiteManager.NeedsDeployKey(site))
        {
            // The server clones with a key of its own for this site: it must be on GitHub first.
            DeployKeyInfo? key = null;
            if (!await UiHelpers.RunAsync("Deploy key GitHub", async () => key = await manager.EnsureDeployKeyAsync(site)))
                return;
            if (!await DeployKeyUi.AuthorizeAsync(manager, site, key!, host.Profile.Name))
            {
                await manager.DiscardDeployKeyAsync(site);
                AnsiConsole.MarkupLine("[yellow]Creazione annullata: la deploy key è stata eliminata dal server. Se l'avevi già aggiunta su GitHub, rimuovila da lì.[/]");
                return;
            }
        }
        await UiHelpers.RunAsync($"Creazione {site.Name}", () => manager.CreateAsync(site));
    }

    /// <summary>
    /// Offers the databases installed on the server (or installs one on the spot) and Redis.
    /// </summary>
    private async Task<(DatabaseKind Db, bool Redis)> ChooseServicesAsync()
    {
        var services = new ServiceManager(host, registry);
        var states = await services.StatusAsync();
        var menu = new ServicesMenu(services);

        const string none = "Nessuno";
        var options = new List<(string Label, ServiceKind? Kind, bool Installed)> { (none, null, true) };
        foreach (var s in states.Where(s => ServiceManager.AsDatabase(s.Kind) is not null))
        {
            var name = ServiceManager.DisplayName(s.Kind);
            options.Add(s.Installed
                ? ($"{name} {s.Version}", s.Kind, true)
                : ($"{name} (non installato: installalo ora)", s.Kind, false));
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
            AnsiConsole.MarkupLine("[yellow]Database non installato: scegline un altro o 'Nessuno'.[/]");
        }

        var redis = states.First(s => s.Kind == ServiceKind.Redis);
        bool useRedis;
        if (redis.Installed)
        {
            useRedis = AnsiConsole.Confirm($"Collegare Redis {Markup.Escape(redis.Version ?? "")}? (aggiunge ConnectionStrings:Redis)", false);
        }
        else
        {
            useRedis = AnsiConsole.Confirm("Serve Redis? (non è installato: lo installo ora)", false)
                       && await menu.InstallAsync(states, ServiceKind.Redis);
        }
        return (db, useRedis);
    }

    public static bool IsValidProjectPath(string v) =>
        v.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
        && Path.GetFileName(v).Length > ".csproj".Length
        && !v.StartsWith('/') && !v.Contains("..") && !v.Contains('\\');

    private static List<string> ParseDomains(string value) =>
        value.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.ToLowerInvariant()).Distinct().ToList();

    private static string Summary(SiteDefinition s) => Markup.Escape($"""
        Nome:        {s.Name}
        Domini:      {string.Join(", ", s.Domains)}
        Repository:  {s.RepositoryUrl} ({s.Branch})
        Progetto:    {s.ProjectPath}
        .NET:        {s.DotnetChannel}   Ambiente: {s.AspNetCoreEnvironment}
        Porta:       127.0.0.1:{s.InternalPort}
        Database:    {s.Database}{(s.Database == DatabaseKind.None ? "" : $" ({s.DatabaseName} / {s.DatabaseUser})")}
        Redis:       {(s.UseRedis ? "sì" : "no")}
        HTTPS:       {(s.EnableHttps ? "sì" : "no")}
        Deploy key:  {(SiteManager.NeedsDeployKey(s) ? "sì, generata per questo sito (da aggiungere su GitHub)" : "no (repository HTTPS)")}
        Percorsi:    {s.Root}, servizio {s.ServiceName}
        """);
}

internal static class PipeExtensions
{
    public static TOut Pipe<TIn, TOut>(this TIn value, Func<TIn, TOut> f) => f(value);
}
