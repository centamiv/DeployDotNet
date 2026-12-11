using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Services;
using Spectre.Console;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

public sealed class UpdateSiteMenu(SiteManager manager, SiteRegistry registry)
{
    private enum Action { Deploy, Rollback, Restart, Status, Env, Settings, Branch, Https, RegenerateConfig, Back }

    private static readonly Dictionary<Action, string> Labels = new()
    {
        [Action.Deploy] = "Deploy ultima versione (pull + publish)",
        [Action.Rollback] = "Rollback a una release precedente",
        [Action.Restart] = "Riavvia servizio",
        [Action.Status] = "Stato e log",
        [Action.Env] = "Variabili d'ambiente / segreti",
        [Action.Settings] = "Impostazioni (progetto .csproj, .NET, ambiente, health check)",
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
                case Action.Settings: await EditSettingsAsync(site); break;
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

    private async Task EditSettingsAsync(SiteDefinition site)
    {
        const string project = "Progetto (.csproj)", channel = ".NET SDK", environment = "ASPNETCORE_ENVIRONMENT",
            health = "Percorso health check", keep = "Release da conservare";

        var choice = Choose("Impostazione da modificare", new[] { project, channel, environment, health, keep, Back }, c => c switch
        {
            project => $"{c}: {site.ProjectPath}",
            channel => $"{c}: {site.DotnetChannel}",
            environment => $"{c}: {site.AspNetCoreEnvironment}",
            health => $"{c}: {site.HealthCheckPath}",
            keep => $"{c}: {site.KeepReleases}",
            _ => c,
        });

        var needsDeploy = false;
        var needsUnit = false;
        switch (choice)
        {
            case Back: return;
            case project:
                site.ProjectPath = await ChooseProjectAsync(site);
                needsDeploy = true;
                break;
            case channel:
                site.DotnetChannel = Choose(".NET SDK", ServerProvisioner.SupportedChannels);
                needsDeploy = true;
                break;
            case environment:
                site.AspNetCoreEnvironment = Ask("ASPNETCORE_ENVIRONMENT:", site.AspNetCoreEnvironment);
                needsUnit = true;
                break;
            case health:
                site.HealthCheckPath = Ask("Percorso health check (es. / o /health):", site.HealthCheckPath,
                    v => v.StartsWith('/') && !v.Any(char.IsWhiteSpace), "Deve iniziare con '/'");
                break;
            case keep:
                site.KeepReleases = AnsiConsole.Prompt(new TextPrompt<int>("Release da conservare:")
                    .DefaultValue(site.KeepReleases)
                    .Validate(n => n is >= 2 and <= 50 ? ValidationResult.Success() : ValidationResult.Error("Tra 2 e 50")));
                break;
        }

        await registry.SaveAsync(site);
        AnsiConsole.MarkupLine("[green]Impostazione salvata.[/]");

        if (needsUnit && site.EntryAssembly is not null)
        {
            await UiHelpers.RunAsync("Aggiornamento servizio", async () =>
            {
                await manager.ApplyUnitAsync(site);
                await manager.RestartAsync(site);
            });
        }
        if (needsDeploy && AnsiConsole.Confirm("Eseguo subito il deploy?"))
        {
            await UiHelpers.RunAsync($"Deploy {site.Name}", () => manager.DeployAsync(site));
        }
    }

    /// <summary>Lets the user pick a .csproj found in the repository, or type a path.</summary>
    private async Task<string> ChooseProjectAsync(SiteDefinition site)
    {
        const string manual = "Inserisci a mano...";
        var projects = await manager.ListProjectFilesAsync(site);
        if (projects.Count > 0)
        {
            var picked = Choose("Progetto da pubblicare (dal repository)", projects.Append(manual));
            if (picked != manual) return picked;
        }
        return Ask("Percorso del .csproj nel repo:", site.ProjectPath,
            AddSiteWizard.IsValidProjectPath, "Percorso relativo a un file .csproj");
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
            var table = new Table().AddColumns("Variabile", "Chiave nell'app", "Valore").Border(TableBorder.Simple);
            foreach (var (k, v) in env) table.AddRow(Markup.Escape(k), $"[grey]{Markup.Escape(Shell.ToConfigKey(k))}[/]", Mask(v));
            AnsiConsole.Write(table);
            AnsiConsole.MarkupLine("[grey]Puoi scrivere la chiave come nell'app (es. Smtp:Password): viene salvata come Smtp__Password.[/]");

            var choice = Choose("Variabili d'ambiente", new[] { add, remove, save, Back });
            if (choice == Back)
            {
                if (!changed || AnsiConsole.Confirm("Scartare le modifiche?", false)) return;
                continue;
            }
            if (choice == add)
            {
                var key = Shell.ToEnvKey(Ask("Chiave (es. Smtp:Password):",
                    validate: k => Shell.EnvKeyRegex().IsMatch(Shell.ToEnvKey(k)),
                    error: "Lettere, cifre, '_' e ':' per le sezioni; deve iniziare con una lettera"));
                AnsiConsole.MarkupLine($"[grey]Variabile: {Markup.Escape(key)} → nell'app: {Markup.Escape(Shell.ToConfigKey(key))}[/]");
                if (env.ContainsKey(key) && !AnsiConsole.Confirm($"{Markup.Escape(key)} esiste già: sovrascrivo?", true)) continue;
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
