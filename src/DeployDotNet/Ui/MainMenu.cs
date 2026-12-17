using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Services;
using Spectre.Console;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

/// <summary>Main menu for a connected server.</summary>
public sealed class MainMenu(RemoteHost host)
{
    private readonly SiteRegistry _registry = new(host);
    private readonly ServerProvisioner _provisioner = new(host);
    private SiteManager Sites => new(host, _registry);
    private ServicesMenu ServicesMenu => new(new ServiceManager(host, _registry));

    private enum Action { List, Add, Update, Remove, Services, Provision, ServerStatus, Disconnect }

    private static readonly Dictionary<Action, string> Labels = new()
    {
        [Action.List] = "Elenco siti",
        [Action.Add] = "Aggiungi sito",
        [Action.Update] = "Aggiorna sito",
        [Action.Remove] = "Rimuovi sito",
        [Action.Services] = "Servizi: database e Redis (installa / disinstalla)",
        [Action.Provision] = "Provisioning server (nginx, .NET, firewall)",
        [Action.ServerStatus] = "Stato server",
        [Action.Disconnect] = "Cambia server / Disconnetti",
    };

    public async Task RunAsync()
    {
        while (true)
        {
            AnsiConsole.WriteLine();
            Header($"{host.Profile.Name} — {host.Profile.User}@{host.Profile.Host}");
            var action = Choose("Cosa vuoi fare?", Enum.GetValues<Action>(), a => Labels[a]);

            switch (action)
            {
                case Action.List: await ListAsync(); break;
                case Action.Add: await new AddSiteWizard(host, _registry).RunAsync(); break;
                case Action.Services: await ServicesMenu.RunAsync(); break;
                case Action.Update: await new UpdateSiteMenu(Sites, _registry, host.Profile.Name).RunAsync(); break;
                case Action.Remove: await RemoveAsync(); break;
                case Action.Provision: await ProvisionAsync(); break;
                case Action.ServerStatus:
                    Header("Stato server");
                    AnsiConsole.WriteLine(await _provisioner.StatusAsync());
                    break;
                case Action.Disconnect: return;
            }
        }
    }

    private async Task ListAsync()
    {
        var sites = await _registry.ListAsync();
        if (sites.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]Nessun sito configurato su questo server.[/]");
            return;
        }

        var table = new Table().Border(TableBorder.Rounded)
            .AddColumns("Sito", "Domini", "Branch", ".NET", "Porta", "DB", "Redis", "HTTPS", "Release", "Ultimo deploy");
        foreach (var s in sites)
        {
            table.AddRow(
                Markup.Escape(s.Name),
                Markup.Escape(string.Join(", ", s.Domains)),
                Markup.Escape(s.Branch),
                s.DotnetChannel,
                s.InternalPort.ToString(),
                s.Database.ToString(),
                s.UseRedis ? "sì" : "-",
                s.HttpsCertificateIssued ? "[green]sì[/]" : s.EnableHttps ? "[yellow]in attesa[/]" : "no",
                Markup.Escape(s.CurrentRelease ?? "-"),
                s.LastDeployedAt?.ToLocalTime().ToString("g") ?? "-");
        }
        AnsiConsole.Write(table);
    }

    private async Task ProvisionAsync()
    {
        Header("Provisioning server");
        var channels = AnsiConsole.Prompt(new MultiSelectionPrompt<string>()
            .Title("Quali SDK .NET installare?")
            .AddChoices(ServerProvisioner.SupportedChannels)
            .Select(ServerProvisioner.SupportedChannels[0]));
        if (!AnsiConsole.Confirm($"Procedo con il provisioning di {Markup.Escape(host.Profile.Host)}?")) return;

        if (await UiHelpers.RunAsync("Provisioning", () => _provisioner.ProvisionAsync(channels))
            && AnsiConsole.Confirm("Vuoi installare ora database o Redis?", false))
        {
            await ServicesMenu.RunAsync();
        }
    }

    private async Task RemoveAsync()
    {
        var sites = await _registry.ListAsync();
        if (sites.Count == 0) { AnsiConsole.MarkupLine("[yellow]Nessun sito da rimuovere.[/]"); return; }

        var names = sites.Select(s => s.Name).Append(Back);
        var name = Choose("Sito da rimuovere", names);
        if (name == Back) return;
        var site = sites.First(s => s.Name == name);

        AnsiConsole.MarkupLine($"[red]Verranno eliminati servizio, configurazione nginx, file in {site.Root} e utente {site.SystemUser}.[/]");
        var dropDb = site.Database != DatabaseKind.None &&
                     AnsiConsole.Confirm($"Eliminare anche il database [bold]{Markup.Escape(site.DatabaseName ?? "")}[/] ({site.Database})? [red]Irreversibile[/]", false);
        var deleteCert = site.HttpsCertificateIssued && AnsiConsole.Confirm("Revocare/eliminare il certificato Let's Encrypt?", true);

        var typed = Ask($"Per confermare digita il nome del sito ([bold]{site.Name}[/]):");
        if (typed != site.Name) { AnsiConsole.MarkupLine("[yellow]Annullato.[/]"); return; }

        await UiHelpers.RunAsync($"Rimozione {site.Name}", () => Sites.RemoveAsync(site, dropDb, deleteCert));
    }
}
