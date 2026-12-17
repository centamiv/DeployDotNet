using DeployDotNet.Models;
using DeployDotNet.Services;
using Spectre.Console;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

/// <summary>Shows a site's deploy key and waits until it has been added on GitHub.</summary>
public static class DeployKeyUi
{
    private const string Verify = "I added the key on GitHub: verify access";
    private const string ShowAgain = "Show the key again";
    private const string Cancel = "Cancel";

    /// <summary>Prints the public key and where to add it. The key goes on a line of its own, unboxed,
    /// so it can be copied in one piece.</summary>
    public static void Show(SiteDefinition site, DeployKeyInfo key, string serverName)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold]Site deploy key[/] (public key: copy it whole, as one line):");
        AnsiConsole.WriteLine();
        Console.WriteLine(key.PublicKey);
        AnsiConsole.WriteLine();
        if (key.Fingerprint is not null)
            AnsiConsole.MarkupLine($"[grey]Fingerprint: {Markup.Escape(key.Fingerprint)}[/]");

        var url = SiteManager.GitHubDeployKeysUrl(site);
        AnsiConsole.MarkupLine(url is not null
            ? $"1. Open [link]{Markup.Escape(url)}[/]"
            : "1. In the repository open Settings → Deploy keys → Add deploy key");
        AnsiConsole.MarkupLine($"2. Title: [bold]{Markup.Escape($"DeployDotNet {site.Name} ({serverName})")}[/]");
        AnsiConsole.MarkupLine("3. Key: paste the key above. Leave \"Allow write access\" [bold]off[/]: read access is enough.");
        AnsiConsole.MarkupLine("4. Add key.");
        AnsiConsole.MarkupLine("[grey]GitHub accepts each key on one repository only: that's why every site has its own.[/]");
    }

    /// <summary>
    /// Before creating a site from an SSH repository: generates its key and waits until it is on GitHub.
    /// Returns false, with the key deleted, if the user gives up.
    /// </summary>
    public static async Task<bool> PrepareForCreateAsync(SiteManager manager, SiteDefinition site, string serverName)
    {
        if (!SiteManager.NeedsDeployKey(site)) return true;

        DeployKeyInfo? key = null;
        if (!await UiHelpers.RunAsync($"GitHub deploy key — {site.Name}", async () => key = await manager.EnsureDeployKeyAsync(site)))
            return false;
        if (await AuthorizeAsync(manager, site, key!, serverName)) return true;

        await manager.DiscardDeployKeyAsync(site);
        AnsiConsole.MarkupLine("[yellow]The deploy key was deleted from the server. If you already added it on GitHub, remove it there too.[/]");
        return false;
    }

    /// <summary>
    /// Shows the key, then lets the user verify access until it works. Returns false if the user gives up.
    /// </summary>
    public static async Task<bool> AuthorizeAsync(SiteManager manager, SiteDefinition site, DeployKeyInfo key, string serverName, bool replacement = false)
    {
        Show(site, key, serverName);
        while (true)
        {
            AnsiConsole.WriteLine();
            var choice = Choose("Once you have added the key on GitHub:", [Verify, ShowAgain, Cancel]);
            if (choice == Cancel) return false;
            if (choice == ShowAgain) { Show(site, key, serverName); continue; }

            var result = await manager.TestDeployKeyAsync(site, replacement);
            if (result.Success)
            {
                AnsiConsole.MarkupLine("[green]✔ The deploy key can access the repository.[/]");
                return true;
            }

            var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(l => !l.StartsWith("==>", StringComparison.Ordinal)).TakeLast(4);
            foreach (var l in lines) AnsiConsole.MarkupLine($"[grey]{Markup.Escape(l)}[/]");
            AnsiConsole.MarkupLine("[yellow]No access yet. Check that you added the key to the right repository (not to your account) and try again: GitHub sometimes takes a few seconds.[/]");
        }
    }
}
