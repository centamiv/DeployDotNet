using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Providers;
using DeployDotNet.Services;
using Spectre.Console;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

/// <summary>Choice and installation of the runtimes (.NET SDK, PHP with FrankenPHP...) on the server.</summary>
public static class RuntimeUi
{
    /// <summary>Asks which stacks and versions to install. The base setup runs in any case.</summary>
    public static async Task<IReadOnlyDictionary<ISiteProvider, IReadOnlyList<string>>> AskAsync(ServerProvisioner provisioner)
    {
        var stacks = AnsiConsole.Prompt(new MultiSelectionPrompt<ISiteProvider>()
            .Title("What will this server host? ([grey]space to select, enter to confirm; what is already installed gets updated[/])")
            .UseConverter(p => Markup.Escape(p.DisplayName))
            .AddChoices(SiteProviders.All)
            .Select(SiteProviders.All[0]));

        var result = new Dictionary<ISiteProvider, IReadOnlyList<string>>();
        foreach (var provider in stacks)
        {
            var installed = await provisioner.InstalledRuntimesAsync(provider);
            result[provider] = provider.SideBySideRuntimes ? AskMany(provider, installed) : [AskOne(provider, installed)];
        }
        return result;
    }

    private static List<string> AskMany(ISiteProvider provider, IReadOnlyList<string> installed)
    {
        var prompt = new MultiSelectionPrompt<RuntimeVersion>()
            .Title($"{Markup.Escape(provider.DisplayName)}: which versions?")
            .UseConverter(v => Label(v, installed))
            .AddChoices(provider.RuntimeVersions);
        var preselected = provider.RuntimeVersions.Where(v => installed.Contains(v.Id)).DefaultIfEmpty(provider.RuntimeVersions[0]);
        foreach (var v in preselected) prompt.Select(v);
        return AnsiConsole.Prompt(prompt).Select(v => v.Id).ToList();
    }

    private static string AskOne(ISiteProvider provider, IReadOnlyList<string> installed)
    {
        // The installed version first: updating it is the common case.
        var versions = provider.RuntimeVersions.OrderByDescending(v => installed.Contains(v.Id)).ToList();
        while (true)
        {
            var picked = AnsiConsole.Prompt(new SelectionPrompt<RuntimeVersion>()
                .Title($"{Markup.Escape(provider.DisplayName)}: which version? (one per server)")
                .UseConverter(v => Label(v, installed))
                .AddChoices(versions));
            if (installed.Count == 0 || installed.Contains(picked.Id) ||
                AnsiConsole.Confirm($"[yellow]Every {provider.Kind} site on this server moves from {string.Join(", ", installed)} to {picked.Id} and restarts.[/] Continue?", false))
                return picked.Id;
        }
    }

    private static string Label(RuntimeVersion v, IReadOnlyList<string> installed) =>
        Markup.Escape(v.Label) + (installed.Contains(v.Id) ? " [green](installed)[/]" : "");

    /// <summary>
    /// Offers to install the runtimes the sites need and the server lacks. Returns the names of the sites
    /// that still cannot be built.
    /// </summary>
    public static async Task<IReadOnlySet<string>> EnsureAsync(RemoteHost host, IReadOnlyList<SiteDefinition> sites)
    {
        var provisioner = new ServerProvisioner(host);
        var blocked = new HashSet<string>();
        foreach (var group in sites.GroupBy(s => s.Kind))
        {
            var provider = SiteProviders.For(group.Key);
            var installed = await provisioner.InstalledRuntimesAsync(provider);
            var missing = group.Where(s => provider.MissingRuntime(s, installed) is not null).ToList();
            if (missing.Count == 0) continue;

            var needed = missing.Select(s => provider.MissingRuntime(s, installed)!).Distinct().ToList();
            var list = string.Join(", ", needed.Select(id => provider.RuntimeVersions.FirstOrDefault(v => v.Id == id)?.Label ?? id));
            AnsiConsole.MarkupLine($"[yellow]This server is missing: {Markup.Escape(list)}.[/]");
            if (AnsiConsole.Confirm("Run provisioning to install it now?", true))
            {
                IReadOnlyList<string> versions = provider.SideBySideRuntimes ? needed : [AskOne(provider, installed)];
                if (await UiHelpers.RunAsync("Provisioning", () => provisioner.ProvisionAsync(
                        new Dictionary<ISiteProvider, IReadOnlyList<string>> { [provider] = versions })))
                    continue;
            }
            blocked.UnionWith(missing.Select(s => s.Name));
        }
        return blocked;
    }
}
