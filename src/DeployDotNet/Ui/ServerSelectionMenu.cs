using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using Spectre.Console;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

/// <summary>Chooses (or registers) the VPS to manage and opens the SSH session.</summary>
public sealed class ServerSelectionMenu(ConfigStore store)
{
    private const string AddServer = "+ Add server";
    private const string RemoveServer = "- Remove server";
    private const string Exit = "Exit";

    public async Task<RemoteHost?> SelectAndConnectAsync()
    {
        while (true)
        {
            var config = store.Load();
            var choices = config.Servers.Select(s => s.Name).ToList();
            choices.AddRange([AddServer, RemoveServer, Exit]);

            Header("Server");
            var choice = Choose("Which server do you want to manage?", choices,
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
                    var toRemove = Choose("Server to remove (from the local config only)", config.Servers.Select(s => s.Name));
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
            AnsiConsole.MarkupLine($"[grey]Connecting to {Markup.Escape(profile.ToString())}...[/]");
            var host = await RemoteHost.ConnectAsync(
                profile,
                confirmHostKey: fp => AnsiConsole.Confirm(
                    $"Unknown host key for {Markup.Escape(profile.Host)}\nSHA256: [yellow]{Markup.Escape(fp)}[/]\nDo you trust it?", false),
                askPassphrase: () => AskSecret("Private key passphrase:"));
            host.OnOutput = RemoteLine;
            await host.EnsureSudoAsync(() => AskSecret($"sudo password for {Markup.Escape(profile.User)}:"));
            AnsiConsole.MarkupLine("[green]Connected.[/]");
            return host;
        }
        catch (Exception ex) when (ex is Renci.SshNet.Common.SshException or System.Net.Sockets.SocketException
                                       or IOException or InvalidOperationException)
        {
            AnsiConsole.MarkupLine($"[red]Connection failed: {Markup.Escape(ex.Message)}[/]");
            if (ex is Renci.SshNet.Common.SshConnectionException && profile.HostKeyFingerprint is not null)
                AnsiConsole.MarkupLine("[yellow]If the host key changed, verify the server before removing and re-adding the profile.[/]");
            Pause();
            return null;
        }
    }

    private static ServerProfile PromptServer(AppConfig config)
    {
        Header("New server");
        var name = Ask("Name (local label):", validate: v => v.Length > 0 && config.Servers.All(s => s.Name != v), error: "Empty or already used name");
        var hostName = Ask("Host or IP:");
        var port = AnsiConsole.Prompt(new TextPrompt<int>("SSH port:").DefaultValue(22));
        var user = Ask("User (with sudo):");
        var key = Ask("Private key:", "~/.ssh/id_ed25519");
        return new ServerProfile { Name = name, Host = hostName, Port = port, User = user, PrivateKeyPath = key };
    }
}
