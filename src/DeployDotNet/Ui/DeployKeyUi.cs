using DeployDotNet.Models;
using DeployDotNet.Services;
using Spectre.Console;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

/// <summary>Shows a site's deploy key and waits until it has been added on GitHub.</summary>
public static class DeployKeyUi
{
    private const string Verify = "Ho aggiunto la chiave su GitHub: verifica l'accesso";
    private const string ShowAgain = "Mostra di nuovo la chiave";
    private const string Cancel = "Annulla";

    /// <summary>Prints the public key and where to add it. The key goes on a line of its own, unboxed,
    /// so it can be copied in one piece.</summary>
    public static void Show(SiteDefinition site, DeployKeyInfo key, string serverName)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[bold]Deploy key del sito[/] (chiave pubblica, da copiare per intero su una riga):");
        AnsiConsole.WriteLine();
        Console.WriteLine(key.PublicKey);
        AnsiConsole.WriteLine();
        if (key.Fingerprint is not null)
            AnsiConsole.MarkupLine($"[grey]Impronta: {Markup.Escape(key.Fingerprint)}[/]");

        var url = SiteManager.GitHubDeployKeysUrl(site);
        AnsiConsole.MarkupLine(url is not null
            ? $"1. Apri [link]{Markup.Escape(url)}[/]"
            : "1. Nel repository apri Settings → Deploy keys → Add deploy key");
        AnsiConsole.MarkupLine($"2. Title: [bold]{Markup.Escape($"DeployDotNet {site.Name} ({serverName})")}[/]");
        AnsiConsole.MarkupLine("3. Key: incolla la chiave qui sopra. Lascia [bold]disattivato[/] \"Allow write access\": basta la lettura.");
        AnsiConsole.MarkupLine("4. Add key.");
        AnsiConsole.MarkupLine("[grey]GitHub accetta ogni chiave su un solo repository: per questo ogni sito ha la sua.[/]");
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
            var choice = Choose("Quando hai aggiunto la chiave su GitHub:", [Verify, ShowAgain, Cancel]);
            if (choice == Cancel) return false;
            if (choice == ShowAgain) { Show(site, key, serverName); continue; }

            var result = await manager.TestDeployKeyAsync(site, replacement);
            if (result.Success)
            {
                AnsiConsole.MarkupLine("[green]✔ Accesso al repository riuscito con la deploy key.[/]");
                return true;
            }

            var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(l => !l.StartsWith("==>", StringComparison.Ordinal)).TakeLast(4);
            foreach (var l in lines) AnsiConsole.MarkupLine($"[grey]{Markup.Escape(l)}[/]");
            AnsiConsole.MarkupLine("[yellow]Accesso non ancora riuscito. Controlla di aver aggiunto la chiave al repository giusto (non al tuo account) e riprova: a volte GitHub impiega qualche secondo.[/]");
        }
    }
}
