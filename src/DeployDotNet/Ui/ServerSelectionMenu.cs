using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using Spectre.Console;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

/// <summary>Chooses (or registers) the VPS to manage and opens the SSH session.</summary>
public sealed class ServerSelectionMenu(ConfigStore store)
{
    private const string AddServer = "+ Aggiungi server";
    private const string RemoveServer = "- Rimuovi server";
    private const string Exit = "Esci";

    public async Task<RemoteHost?> SelectAndConnectAsync()
    {
        while (true)
        {
            var config = store.Load();
            var choices = config.Servers.Select(s => s.Name).ToList();
            choices.AddRange([AddServer, RemoveServer, Exit]);

            Header("Server");
            var choice = Choose("Quale server vuoi gestire?", choices,
                n => config.Servers.FirstOrDefault(s => s.Name == n)?.ToString() ?? n);

            switch (choice)
            {
                case Exit:
                    return null;
                case AddServer:
                    config.Servers.Add(PromptServer(config));
                    store.Save(config);
                    continue;
                case RemoveServer:
                    if (config.Servers.Count == 0) continue;
                    var toRemove = Choose("Server da rimuovere (solo dalla config locale)", config.Servers.Select(s => s.Name));
                    config.Servers.RemoveAll(s => s.Name == toRemove);
                    store.Save(config);
                    continue;
            }

            var profile = config.Servers.First(s => s.Name == choice);
            var host = await ConnectAsync(profile);
            if (host is null) continue;

            config.LastServer = profile.Name;
            store.Save(config); // persists a newly pinned host key fingerprint
            return host;
        }
    }

    private static async Task<RemoteHost?> ConnectAsync(ServerProfile profile)
    {
        try
        {
            // No spinner (AnsiConsole.Status) here: the host key confirmation and the passphrase
            // prompt can fire during the connection, and Spectre forbids prompts inside live displays.
            AnsiConsole.MarkupLine($"[grey]Connessione a {Markup.Escape(profile.ToString())}...[/]");
            var host = await RemoteHost.ConnectAsync(
                profile,
                confirmHostKey: fp => AnsiConsole.Confirm(
                    $"Host key sconosciuta per {Markup.Escape(profile.Host)}\nSHA256: [yellow]{Markup.Escape(fp)}[/]\nLa consideri attendibile?", false),
                askPassphrase: () => AskSecret("Passphrase della chiave privata:"));
            host.OnOutput = RemoteLine;
            await host.EnsureSudoAsync(() => AskSecret($"Password sudo per {Markup.Escape(profile.User)}:"));
            AnsiConsole.MarkupLine("[green]Connesso.[/]");
            return host;
        }
        catch (Exception ex) when (ex is Renci.SshNet.Common.SshException or System.Net.Sockets.SocketException
                                       or IOException or InvalidOperationException)
        {
            AnsiConsole.MarkupLine($"[red]Connessione fallita: {Markup.Escape(ex.Message)}[/]");
            if (ex is Renci.SshNet.Common.SshConnectionException && profile.HostKeyFingerprint is not null)
                AnsiConsole.MarkupLine("[yellow]Se la host key è cambiata, verifica il server prima di rimuovere e riaggiungere il profilo.[/]");
            Pause();
            return null;
        }
    }

    private static ServerProfile PromptServer(AppConfig config)
    {
        Header("Nuovo server");
        var name = Ask("Nome (etichetta locale):", validate: v => v.Length > 0 && config.Servers.All(s => s.Name != v), error: "Nome vuoto o già usato");
        var hostName = Ask("Host o IP:");
        var port = AnsiConsole.Prompt(new TextPrompt<int>("Porta SSH:").DefaultValue(22));
        var user = Ask("Utente (con sudo):");
        var key = Ask("Chiave privata:", "~/.ssh/id_ed25519");
        return new ServerProfile { Name = name, Host = hostName, Port = port, User = user, PrivateKeyPath = key };
    }
}
