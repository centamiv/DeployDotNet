using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Services;
using Spectre.Console;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

public sealed class UpdateSiteMenu(SiteManager manager, SiteRegistry registry)
{
    private enum Action { Deploy, Rollback, Restart, Status, Env, Branch, Https, RegenerateConfig, Back }

    private static readonly Dictionary<Action, string> Labels = new()
    {
        [Action.Deploy] = "Deploy ultima versione (pull + publish)",
        [Action.Rollback] = "Rollback a una release precedente",
        [Action.Restart] = "Riavvia servizio",
        [Action.Status] = "Stato e log",
        [Action.Env] = "Variabili d'ambiente / segreti",
        [Action.Branch] = "Cambia branch",
        [Action.Https] = "Abilita / rinnova HTTPS",
        [Action.RegenerateConfig] = "Rigenera configurazione systemd + nginx",
        [Action.Back] = Back,
    };

    public async Task RunAsync()
    {
        var sites = await registry.ListAsync();
        if (sites.Count == 0) { AnsiConsole.MarkupLine("[yellow]Nessun sito configurato.[/]"); return; }

        var name = Choose("Quale sito?", sites.Select(s => s.Name).Append(Back));
        if (name == Back) return;

        while (true)
        {
            // Always reload: the manifest on the server is the source of truth.
            var site = await registry.GetAsync(name);
            if (site is null) return;

            Header($"Aggiorna {site.Name} — release {site.CurrentRelease ?? "-"}");
            var action = Choose("Operazione", Enum.GetValues<Action>(), a => Labels[a]);
            switch (action)
            {
                case Action.Back: return;
                case Action.Deploy:
                    await UiHelpers.RunAsync($"Deploy {site.Name}", () => manager.DeployAsync(site));
                    break;
                case Action.Rollback: await RollbackAsync(site); break;
                case Action.Restart:
                    await UiHelpers.RunAsync("Riavvio", () => manager.RestartAsync(site));
                    break;
                case Action.Status:
                    AnsiConsole.WriteLine(await manager.StatusAsync(site));
                    break;
                case Action.Env: await EditEnvAsync(site); break;
                case Action.Branch:
                    site.Branch = Ask("Nuovo branch:", site.Branch);
                    await registry.SaveAsync(site);
                    if (AnsiConsole.Confirm("Eseguo subito il deploy?"))
                        await UiHelpers.RunAsync($"Deploy {site.Name}", () => manager.DeployAsync(site));
                    break;
                case Action.Https: await HttpsAsync(site); break;
                case Action.RegenerateConfig:
                    await UiHelpers.RunAsync("Rigenerazione configurazione", async () =>
                    {
                        await manager.ApplyUnitAsync(site);
                        await manager.ApplyNginxAsync(site);
                        await manager.RestartAsync(site);
                    });
                    break;
            }
        }
    }

    private async Task RollbackAsync(SiteDefinition site)
    {
        var releases = (await manager.ListReleasesAsync(site)).Where(r => r != site.CurrentRelease).ToList();
        if (releases.Count == 0) { AnsiConsole.MarkupLine("[yellow]Nessuna release precedente disponibile.[/]"); return; }
        var release = Choose("Release da attivare", releases.Append(Back));
        if (release == Back) return;
        await UiHelpers.RunAsync($"Rollback a {release}", () => manager.ActivateAsync(site, release));
    }

    private async Task HttpsAsync(SiteDefinition site)
    {
        site.EnableHttps = true;
        site.LetsEncryptEmail = Ask("Email per Let's Encrypt:", site.LetsEncryptEmail, v => v.Contains('@'), "Email non valida");
        if (!AnsiConsole.Confirm("Accetti i termini di servizio di Let's Encrypt?", false)) return;
        await UiHelpers.RunAsync("Certificato HTTPS", () => manager.IssueCertificateAsync(site));
    }

    private async Task EditEnvAsync(SiteDefinition site)
    {
        const string add = "+ Aggiungi / modifica", remove = "- Rimuovi", save = "Salva e riavvia";
        var env = await manager.ReadEnvAsync(site);
        var changed = false;
        while (true)
        {
            var table = new Table().AddColumns("Chiave", "Valore").Border(TableBorder.Simple);
            foreach (var (k, v) in env) table.AddRow(Markup.Escape(k), Mask(v));
            AnsiConsole.Write(table);
            AnsiConsole.MarkupLine("[grey]Suggerimento: usa '__' per le sezioni, es. ConnectionStrings__DefaultConnection[/]");

            var choice = Choose("Variabili d'ambiente", new[] { add, remove, save, Back });
            if (choice == Back)
            {
                if (!changed || AnsiConsole.Confirm("Scartare le modifiche?", false)) return;
                continue;
            }
            if (choice == add)
            {
                var key = Ask("Chiave:", validate: k => Shell.EnvKeyRegex().IsMatch(k), error: "Lettere, cifre e '_'");
                env[key] = AskSecret("Valore:");
                changed = true;
            }
            else if (choice == remove && env.Count > 0)
            {
                env.Remove(Choose("Chiave da rimuovere", env.Keys));
                changed = true;
            }
            else if (choice == save)
            {
                await UiHelpers.RunAsync("Salvataggio variabili", async () =>
                {
                    await manager.WriteEnvAsync(site, env);
                    await manager.RestartAsync(site);
                });
                return;
            }
        }
    }

    private static string Mask(string v) => v.Length <= 4 ? "****" : Markup.Escape(v[..2]) + "…" + $"[grey]({v.Length} car.)[/]";
}
