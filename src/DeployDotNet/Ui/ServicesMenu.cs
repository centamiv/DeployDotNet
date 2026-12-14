using DeployDotNet.Models;
using DeployDotNet.Services;
using Spectre.Console;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

/// <summary>Install / uninstall databases and Redis on the connected server.</summary>
public sealed class ServicesMenu(ServiceManager services)
{
    private enum Action { Install, Uninstall, Back }

    private static readonly Dictionary<Action, string> Labels = new()
    {
        [Action.Install] = "Installa servizio",
        [Action.Uninstall] = "Disinstalla servizio",
        [Action.Back] = Back,
    };

    public async Task RunAsync()
    {
        while (true)
        {
            Header("Servizi (database e cache)");
            IReadOnlyList<ServiceState> states;
            try { states = await services.StatusAsync(); }
            catch (Exception ex) when (ex is Infrastructure.RemoteCommandException or InvalidOperationException)
            {
                AnsiConsole.MarkupLine($"[red]✘ {Markup.Escape(ex.Message)}[/]");
                return;
            }
            await RenderAsync(states);

            switch (Choose("Cosa vuoi fare?", Enum.GetValues<Action>(), a => Labels[a]))
            {
                case Action.Install: await InstallAsync(states); break;
                case Action.Uninstall: await UninstallAsync(states); break;
                case Action.Back: return;
            }
        }
    }

    private async Task RenderAsync(IReadOnlyList<ServiceState> states)
    {
        var sites = await services.ListSitesAsync();
        var table = new Table().Border(TableBorder.Rounded).AddColumns("Servizio", "Stato", "Versione", "Origine", "Usato da");
        foreach (var s in states)
        {
            var users = ServiceManager.UsersOf(s.Kind, sites);
            table.AddRow(
                ServiceManager.DisplayName(s.Kind),
                !s.Installed ? "[grey]non installato[/]" : s.Active ? "[green]attivo[/]" : $"[yellow]{Markup.Escape(s.State ?? "?")}[/]",
                Markup.Escape(s.Version ?? "-"),
                Markup.Escape(s.Source ?? "-"),
                users.Count == 0 ? "-" : Markup.Escape(string.Join(", ", users)));
        }
        AnsiConsole.Write(table);
    }

    /// <summary>Asks which service and version to install, then installs it. Returns true on success.</summary>
    public async Task<bool> InstallAsync(IReadOnlyList<ServiceState> states, ServiceKind? only = null)
    {
        var available = states.Where(s => !s.Installed && (only is null || s.Kind == only)).Select(s => s.Kind).ToList();
        if (available.Count == 0)
        {
            AnsiConsole.MarkupLine("[yellow]Tutti i servizi sono già installati. Per cambiare versione disinstalla prima il servizio.[/]");
            return false;
        }

        ServiceKind kind;
        if (only is not null) kind = only.Value;
        else
        {
            var choice = PickService("Servizio da installare", available);
            if (choice is null) return false;
            kind = choice.Value;
        }

        var name = ServiceManager.DisplayName(kind);
        var version = Choose($"Versione di {name}", ServiceManager.Versions(kind), v => v.Label);

        string? edition = null;
        var memoryMb = 0;
        switch (kind)
        {
            case ServiceKind.SqlServer:
                AnsiConsole.MarkupLine("[yellow]Su Ubuntu 26.04 Microsoft distribuisce SQL Server 2025 solo nel canale di anteprima (preview): non è ancora supportato per la produzione. Servono almeno 2 GB di RAM.[/]");
                edition = Choose("Edizione", ServiceManager.SqlServerEditions, e => e.Label).Pid;
                var total = await services.TotalMemoryMbAsync();
                memoryMb = AnsiConsole.Prompt(new TextPrompt<int>("Memoria massima per SQL Server (MB):")
                    .DefaultValue(Math.Max(2048, total / 2))
                    .Validate(v => v >= 2048 ? ValidationResult.Success() : ValidationResult.Error("Almeno 2048 MB")));
                AnsiConsole.MarkupLine("Licenza: https://go.microsoft.com/fwlink/?LinkId=2104078");
                if (!AnsiConsole.Confirm($"Accetti le condizioni di licenza di SQL Server ({edition})?", false))
                {
                    AnsiConsole.MarkupLine("[yellow]Installazione annullata.[/]");
                    return false;
                }
                break;
            case ServiceKind.Redis:
                memoryMb = AnsiConsole.Prompt(new TextPrompt<int>("Memoria massima per Redis in MB (0 = nessun limite; oltre il limite elimina le chiavi meno usate):")
                    .DefaultValue(256)
                    .Validate(v => v >= 0 ? ValidationResult.Success() : ValidationResult.Error("Valore non valido")));
                break;
        }

        if (!AnsiConsole.Confirm($"Installo {name} ({version.Id})?")) return false;
        return await UiHelpers.RunAsync($"Installazione {name}", () => services.InstallAsync(kind, version.Id, edition, memoryMb));
    }

    private static ServiceKind? PickService(string title, IReadOnlyList<ServiceKind> kinds)
    {
        var labels = kinds.Select(ServiceManager.DisplayName).Append(Back).ToList();
        var picked = Choose(title, labels);
        return picked == Back ? null : kinds[labels.IndexOf(picked)];
    }

    private async Task UninstallAsync(IReadOnlyList<ServiceState> states)
    {
        var installed = states.Where(s => s.Installed).Select(s => s.Kind).ToList();
        if (installed.Count == 0) { AnsiConsole.MarkupLine("[yellow]Nessun servizio installato.[/]"); return; }

        var choice = PickService("Servizio da disinstallare", installed);
        if (choice is null) return;
        var kind = choice.Value;
        var name = ServiceManager.DisplayName(kind);

        var users = await services.SitesUsingAsync(kind);
        if (users.Count > 0)
        {
            AnsiConsole.MarkupLine($"[red]{name} è usato da: {Markup.Escape(string.Join(", ", users))}. Rimuovi prima quei siti.[/]");
            return;
        }

        var deleteData = AnsiConsole.Confirm(
            $"Eliminare anche i dati e la configurazione di {name}? [red]Irreversibile[/] (con 'no' i dati restano su disco e una reinstallazione della stessa versione li ritrova)",
            false);
        var typed = Ask($"Per confermare digita [bold]{name}[/]:");
        if (!string.Equals(typed, name, StringComparison.OrdinalIgnoreCase)) { AnsiConsole.MarkupLine("[yellow]Annullato.[/]"); return; }

        await UiHelpers.RunAsync($"Disinstallazione {name}", () => services.UninstallAsync(kind, deleteData));
    }
}
