using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Services;
using Spectre.Console;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

/// <summary>Set up, run, verify and restore the server's backups.</summary>
public sealed class BackupUi(BackupManager backups, SiteRegistry registry)
{
    private enum Action { Configure, Run, List, Verify, Restore, TurnOff, Back }

    private static readonly Dictionary<Action, string> Labels = new()
    {
        [Action.Configure] = "Configure destination and schedule",
        [Action.Run] = "Back up now",
        [Action.List] = "List backups",
        [Action.Verify] = "Verify a backup (loads the databases into temporary ones)",
        [Action.Restore] = "Restore a site from a backup",
        [Action.TurnOff] = "Turn off the daily backup",
        [Action.Back] = UiHelpers.Back,
    };

    private enum Destination { S3, Sftp, Folder }

    private static readonly Dictionary<Destination, string> DestinationLabels = new()
    {
        [Destination.S3] = "S3-compatible object storage (AWS, Backblaze B2, Cloudflare R2, Hetzner...)",
        [Destination.Sftp] = "SFTP server or storage box",
        [Destination.Folder] = "A folder of this server (for trials: it is lost with the server)",
    };

    public async Task RunAsync()
    {
        while (true)
        {
            Header("Backups");
            IReadOnlyDictionary<string, string>? config;
            try
            {
                config = await backups.ReadConfigAsync();
                if (config is null) AnsiConsole.MarkupLine("[yellow]Backups are not configured.[/]");
                else
                {
                    AnsiConsole.MarkupLine($"Destination: {Markup.Escape(config.GetValueOrDefault("RESTIC_REPOSITORY", "?"))}");
                    AnsiConsole.MarkupLine($"Daily timer: {Markup.Escape(await backups.ScheduleAsync())}");
                }
            }
            catch (Exception ex) when (ex is RemoteCommandException or InvalidOperationException)
            {
                AnsiConsole.MarkupLine($"[red]✘ {Markup.Escape(ex.Message)}[/]");
                return;
            }

            Action[] actions = config is null ? [Action.Configure, Action.Back] : Enum.GetValues<Action>();
            switch (Choose("What do you want to do?", actions, a => Labels[a]))
            {
                case Action.Configure: await ConfigureAsync(config); break;
                case Action.Run: await UiHelpers.RunAsync("Backing up", () => backups.RunNowAsync()); break;
                case Action.List: await UiHelpers.RunAsync("Backups", () => backups.ListAsync()); break;
                case Action.Verify:
                    var snapshot = AskSnapshot();
                    await UiHelpers.RunAsync("Verifying the backup", () => backups.VerifyAsync(snapshot));
                    break;
                case Action.Restore: await RestoreAsync(); break;
                case Action.TurnOff: await UiHelpers.RunAsync("Turning off the daily backup", () => backups.EnableScheduleAsync(false)); break;
                case Action.Back: return;
            }
        }
    }

    private static string AskSnapshot() =>
        Ask("Snapshot (the ID shown by List backups, or latest)", "latest", BackupManager.IsValidSnapshot, "An ID of at least 8 characters, or latest");

    private async Task ConfigureAsync(IReadOnlyDictionary<string, string>? current)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        var destination = Choose("Where to keep the backups? Choose somewhere other than this server.",
            Enum.GetValues<Destination>(), d => DestinationLabels[d]);
        switch (destination)
        {
            case Destination.S3:
                var endpoint = Ask("Endpoint and bucket (e.g. s3.eu-central-003.backblazeb2.com/my-bucket/modelspace):",
                    validate: v => v.Contains('/') && !v.Any(char.IsWhiteSpace), error: "endpoint/bucket, without spaces");
                variables["RESTIC_REPOSITORY"] = $"s3:{(endpoint.Contains("://") ? endpoint : "https://" + endpoint)}";
                variables["AWS_ACCESS_KEY_ID"] = Ask("Access key ID:");
                variables["AWS_SECRET_ACCESS_KEY"] = AskSecret("Secret access key:");
                break;
            case Destination.Sftp:
                var target = Ask("Destination as user@host:folder (e.g. u12345@u12345.your-storagebox.de:backups):",
                    validate: v => v.IndexOf('@') > 0 && v.IndexOf(':') > v.IndexOf('@') + 1 && !v.Any(char.IsWhiteSpace), error: "user@host:folder");
                variables["RESTIC_REPOSITORY"] = $"sftp:{target}";
                variables["SFTP_PORT"] = AskNumber("SSH port", 22, 1, 65535).ToString();
                break;
            case Destination.Folder:
                variables["RESTIC_REPOSITORY"] = Ask("Folder", "/var/backups/deploydotnet",
                    v => v.StartsWith('/'), "An absolute path");
                break;
        }

        // The same password is needed to open a repository that already exists.
        var sameRepository = current?.GetValueOrDefault("RESTIC_REPOSITORY") == variables["RESTIC_REPOSITORY"];
        var existing = !sameRepository && AnsiConsole.Confirm("Does this destination already hold backups made with this tool?", false);
        string password;
        if (sameRepository) password = current!["RESTIC_PASSWORD"];
        else if (existing) password = AskSecret("Their password:");
        else
        {
            password = Shell.GeneratePassword(32);
            AnsiConsole.MarkupLine($"Backup password: [bold]{Markup.Escape(password)}[/]");
            AnsiConsole.MarkupLine("[red]Save it now in a password manager, away from this server: without it the backups cannot be read.[/]");
            while (!AnsiConsole.Confirm("Have you saved it?", false)) { }
        }
        variables["RESTIC_PASSWORD"] = password;

        variables["KEEP_DAILY"] = AskNumber("Daily backups to keep", 7, 1, 90).ToString();
        variables["KEEP_WEEKLY"] = AskNumber("Weekly backups to keep", 4, 0, 52).ToString();
        variables["KEEP_MONTHLY"] = AskNumber("Monthly backups to keep", 6, 0, 120).ToString();
        var ping = AnsiConsole.Prompt(new TextPrompt<string>("Address to call after each good backup, e.g. of Healthchecks.io (empty for none):")
            .AllowEmpty()).Trim();
        if (ping.Length > 0) variables["PING_URL"] = ping;
        var time = Ask("Time of the daily backup (server's time)", "03:30", BackupManager.IsValidTime, "HH:MM");

        if (!await UiHelpers.RunAsync("Installing the backups", () => backups.InstallAsync(new BackupSettings(variables, time)))) return;

        if (destination == Destination.Sftp)
        {
            AnsiConsole.MarkupLine("Authorize this key on the SFTP account, then continue:");
            AnsiConsole.WriteLine(await backups.PublicKeyAsync());
            Pause();
        }

        if (!await UiHelpers.RunAsync("Opening the destination", () => backups.InitAsync())) return;

        // A rebuilt server is still empty: a backup of it would become the latest one.
        if (existing && !AnsiConsole.Confirm("Turn on the daily backup now? Answer no if you still have to restore the sites.", false)) return;

        if (await UiHelpers.RunAsync("Turning on the daily backup", () => backups.EnableScheduleAsync(true))
            && AnsiConsole.Confirm("Back up now?", !existing))
        {
            await UiHelpers.RunAsync("Backing up", () => backups.RunNowAsync());
        }
    }

    private async Task RestoreAsync()
    {
        // A site that uses another's data is restored with it.
        var sites = (await registry.ListAsync()).Where(s => s.SharesWith is null).ToList();
        if (sites.Count == 0) { AnsiConsole.MarkupLine("[yellow]No sites on this server: recreate them first (Restore / import sites from a file).[/]"); return; }

        var name = Choose("Site to restore", sites.Select(s => s.Name).Append(UiHelpers.Back));
        if (name == UiHelpers.Back) return;
        var snapshot = AskSnapshot();

        AnsiConsole.MarkupLine($"[red]The database of {Markup.Escape(name)} is replaced with the one of the backup, and its files are put back. " +
                               "The site is stopped meanwhile. What was written after the backup is lost.[/]");
        var typed = Ask($"To confirm, type the site name ([bold]{Markup.Escape(name)}[/]):");
        if (typed != name) { AnsiConsole.MarkupLine("[yellow]Cancelled.[/]"); return; }

        await UiHelpers.RunAsync($"Restoring {name}", () => backups.RestoreAsync(name, snapshot));
    }
}
