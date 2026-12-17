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

    private enum Action { List, Add, Update, Remove, Export, Import, Services, Provision, ServerStatus, Disconnect }

    private static readonly Dictionary<Action, string> Labels = new()
    {
        [Action.List] = "List sites",
        [Action.Add] = "Add site",
        [Action.Update] = "Manage site",
        [Action.Remove] = "Remove site",
        [Action.Export] = "Export sites to a file (configuration backup)",
        [Action.Import] = "Restore / import sites from a file",
        [Action.Services] = "Services: databases and Redis (install / uninstall)",
        [Action.Provision] = "Provision server (nginx, .NET, firewall)",
        [Action.ServerStatus] = "Server status",
        [Action.Disconnect] = "Switch server / Disconnect",
    };

    public async Task RunAsync()
    {
        while (true)
        {
            AnsiConsole.WriteLine();
            Header($"{host.Profile.Name} — {host.Profile.User}@{host.Profile.Host}");
            var action = Choose("What do you want to do?", Enum.GetValues<Action>(), a => Labels[a]);

            switch (action)
            {
                case Action.List: await ListAsync(); break;
                case Action.Add: await new AddSiteWizard(host, _registry).RunAsync(); break;
                case Action.Services: await ServicesMenu.RunAsync(); break;
                case Action.Update: await new UpdateSiteMenu(Sites, _registry, host.Profile.Name).RunAsync(); break;
                case Action.Remove: await RemoveAsync(); break;
                case Action.Export: await ExportAsync(); break;
                case Action.Import: await new ImportSitesUi(host, _registry).RunAsync(); break;
                case Action.Provision: await ProvisionAsync(); break;
                case Action.ServerStatus:
                    Header("Server status");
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
            AnsiConsole.MarkupLine("[yellow]No sites configured on this server.[/]");
            return;
        }

        var table = new Table().Border(TableBorder.Rounded)
            .AddColumns("Site", "Domains", "Branch", ".NET", "Port", "DB", "Redis", "HTTPS", "Release", "Last deploy");
        foreach (var s in sites)
        {
            table.AddRow(
                Markup.Escape(s.Name),
                Markup.Escape(string.Join(", ", s.Domains)),
                Markup.Escape(s.Branch),
                s.DotnetChannel,
                s.InternalPort.ToString(),
                s.Database.ToString(),
                s.UseRedis ? "yes" : "-",
                s.HttpsCertificateIssued ? "[green]yes[/]" : s.EnableHttps ? "[yellow]pending[/]" : "no",
                Markup.Escape(s.CurrentRelease ?? "-"),
                s.LastDeployedAt?.ToLocalTime().ToString("g") ?? "-");
        }
        AnsiConsole.Write(table);
    }

    private async Task ExportAsync()
    {
        var sites = await _registry.ListAsync();
        if (sites.Count == 0) { AnsiConsole.MarkupLine("[yellow]No sites to export.[/]"); return; }

        var prompt = new MultiSelectionPrompt<SiteDefinition>()
            .Title("Which sites do you want to export? ([grey]space to select, enter to confirm[/])")
            .NotRequired()
            .PageSize(15)
            .UseConverter(s => Markup.Escape($"{s.Name}  ({string.Join(", ", s.Domains)})"))
            .AddChoices(sites);
        foreach (var s in sites) prompt.Select(s);
        var selected = AnsiConsole.Prompt(prompt);
        if (selected.Count == 0) { AnsiConsole.MarkupLine("[yellow]No site selected.[/]"); return; }

        await ExportSitesUi.RunAsync(Sites, selected, host, selected.Count == 1 ? selected[0].Name : host.Profile.Name);
    }

    private async Task ProvisionAsync()
    {
        Header("Provisioning server");
        var channels = AnsiConsole.Prompt(new MultiSelectionPrompt<string>()
            .Title("Which .NET SDKs do you want to install?")
            .AddChoices(ServerProvisioner.SupportedChannels)
            .Select(ServerProvisioner.SupportedChannels[0]));
        if (!AnsiConsole.Confirm($"Provision {Markup.Escape(host.Profile.Host)}?")) return;

        if (await UiHelpers.RunAsync("Provisioning", () => _provisioner.ProvisionAsync(channels))
            && AnsiConsole.Confirm("Install a database or Redis now?", false))
        {
            await ServicesMenu.RunAsync();
        }
    }

    private async Task RemoveAsync()
    {
        var sites = await _registry.ListAsync();
        if (sites.Count == 0) { AnsiConsole.MarkupLine("[yellow]No sites to remove.[/]"); return; }

        var names = sites.Select(s => s.Name).Append(Back);
        var name = Choose("Site to remove", names);
        if (name == Back) return;
        var site = sites.First(s => s.Name == name);

        AnsiConsole.MarkupLine($"[red]This deletes the service, the nginx configuration, the files in {site.Root} and the user {site.SystemUser}.[/]");
        var dropDb = site.Database != DatabaseKind.None &&
                     AnsiConsole.Confirm($"Also delete the database [bold]{Markup.Escape(site.DatabaseName ?? "")}[/] ({site.Database})? [red]This cannot be undone[/]", false);
        var deleteCert = site.HttpsCertificateIssued && AnsiConsole.Confirm("Revoke/delete the Let's Encrypt certificate?", true);

        var typed = Ask($"To confirm, type the site name ([bold]{site.Name}[/]):");
        if (typed != site.Name) { AnsiConsole.MarkupLine("[yellow]Cancelled.[/]"); return; }

        await UiHelpers.RunAsync($"Removing {site.Name}", () => Sites.RemoveAsync(site, dropDb, deleteCert));
    }
}
