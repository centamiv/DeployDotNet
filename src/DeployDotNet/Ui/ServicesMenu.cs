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
        [Action.Install] = "Install a service",
        [Action.Uninstall] = "Uninstall a service",
        [Action.Back] = Back,
    };

    public async Task RunAsync()
    {
        while (true)
        {
            Header("Services (databases and cache)");
            IReadOnlyList<ServiceState> states;
            try { states = await services.StatusAsync(); }
            catch (Exception ex) when (ex is Infrastructure.RemoteCommandException or InvalidOperationException)
            {
                AnsiConsole.MarkupLine($"[red]✘ {Markup.Escape(ex.Message)}[/]");
                return;
            }
            await RenderAsync(states);

            switch (Choose("What do you want to do?", Enum.GetValues<Action>(), a => Labels[a]))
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
        var table = new Table().Border(TableBorder.Rounded).AddColumns("Service", "State", "Version", "Source", "Used by");
        foreach (var s in states)
        {
            var users = ServiceManager.UsersOf(s.Kind, sites);
            table.AddRow(
                ServiceManager.DisplayName(s.Kind),
                !s.Installed ? "[grey]not installed[/]" : s.Active ? "[green]active[/]" : $"[yellow]{Markup.Escape(s.State ?? "?")}[/]",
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
            AnsiConsole.MarkupLine("[yellow]All services are already installed. To change version, uninstall the service first.[/]");
            return false;
        }

        ServiceKind kind;
        if (only is not null) kind = only.Value;
        else
        {
            var choice = PickService("Service to install", available);
            if (choice is null) return false;
            kind = choice.Value;
        }

        var name = ServiceManager.DisplayName(kind);
        var version = Choose($"{name} version", ServiceManager.Versions(kind), v => v.Label);

        string? edition = null;
        var memoryMb = 0;
        var redisForQueues = false;
        switch (kind)
        {
            case ServiceKind.SqlServer:
                AnsiConsole.MarkupLine("[yellow]On Ubuntu 26.04 Microsoft ships SQL Server 2025 only in the preview channel: it is not supported for production yet. It needs at least 2 GB of RAM.[/]");
                edition = Choose("Edition", ServiceManager.SqlServerEditions, e => e.Label).Pid;
                var total = await services.TotalMemoryMbAsync();
                memoryMb = AnsiConsole.Prompt(new TextPrompt<int>("Maximum memory for SQL Server (MB):")
                    .DefaultValue(Math.Max(2048, total / 2))
                    .Validate(v => v >= 2048 ? ValidationResult.Success() : ValidationResult.Error("At least 2048 MB")));
                AnsiConsole.MarkupLine("License: https://go.microsoft.com/fwlink/?LinkId=2104078");
                if (!AnsiConsole.Confirm($"Do you accept the SQL Server ({edition}) license terms?", false))
                {
                    AnsiConsole.MarkupLine("[yellow]Installation cancelled.[/]");
                    return false;
                }
                break;
            case ServiceKind.Redis:
                memoryMb = AnsiConsole.Prompt(new TextPrompt<int>("Maximum memory for Redis in MB (0 = no limit; above the limit the least used keys are evicted):")
                    .DefaultValue(256)
                    .Validate(v => v >= 0 ? ValidationResult.Success() : ValidationResult.Error("Invalid value")));
                const string cacheOnly = "Cache only: any key may be evicted when memory is full",
                    queues = "Cache and queues (Laravel Horizon, Redis queues): only keys with an expiry are evicted";
                if (memoryMb > 0) redisForQueues = Choose("What will Redis hold?", [cacheOnly, queues]) == queues;
                break;
        }

        if (!AnsiConsole.Confirm($"Install {name} ({version.Id})?")) return false;
        return await UiHelpers.RunAsync($"Installing {name}", () => services.InstallAsync(kind, version.Id, edition, memoryMb, redisForQueues));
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
        if (installed.Count == 0) { AnsiConsole.MarkupLine("[yellow]No services installed.[/]"); return; }

        var choice = PickService("Service to uninstall", installed);
        if (choice is null) return;
        var kind = choice.Value;
        var name = ServiceManager.DisplayName(kind);

        var users = await services.SitesUsingAsync(kind);
        if (users.Count > 0)
        {
            AnsiConsole.MarkupLine($"[red]{name} is used by: {Markup.Escape(string.Join(", ", users))}. Remove those sites first.[/]");
            return;
        }

        var deleteData = AnsiConsole.Confirm(
            $"Also delete the data and configuration of {name}? [red]This cannot be undone[/] (with 'no' the data stays on disk and reinstalling the same version finds it again)",
            false);
        var typed = Ask($"To confirm, type [bold]{name}[/]:");
        if (!string.Equals(typed, name, StringComparison.OrdinalIgnoreCase)) { AnsiConsole.MarkupLine("[yellow]Cancelled.[/]"); return; }

        await UiHelpers.RunAsync($"Uninstalling {name}", () => services.UninstallAsync(kind, deleteData));
    }
}
