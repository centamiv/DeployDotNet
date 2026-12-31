using DeployDotNet.Infrastructure;
using DeployDotNet.Models;

namespace DeployDotNet.Services;

/// <summary>Where and when the server's backups are made.</summary>
/// <param name="Variables">RESTIC_REPOSITORY, RESTIC_PASSWORD, credentials of the destination, retention, ping address.</param>
/// <param name="Time">Daily time of the backup, HH:MM in the server's time zone.</param>
public sealed record BackupSettings(IReadOnlyDictionary<string, string> Variables, string Time);

/// <summary>
/// Encrypted backups with restic, of every site of the server: database dumps, uploaded files and
/// configuration. The work is done by a script installed on the server, run daily by a systemd timer.
/// </summary>
public sealed class BackupManager(RemoteHost host)
{
    public const string ConfigPath = RemotePaths.SecretsDir + "/backup.env";
    public const string RunnerPath = "/usr/local/lib/deploydotnet/backup.sh";
    public const string PublicKeyPath = RemotePaths.SecretsDir + "/backup_ed25519.pub";

    public async Task<IReadOnlyDictionary<string, string>?> ReadConfigAsync(CancellationToken ct = default)
    {
        var content = await host.ReadFileAsync(ConfigPath, sudo: true, ct: ct);
        return content is null ? null : Parse(content);
    }

    /// <summary>Installs restic, the runner and the timer (left off). Creates the SFTP key.</summary>
    public async Task InstallAsync(BackupSettings settings, CancellationToken ct = default)
    {
        await WriteRunnerAsync(ct);
        await host.WriteFileAsync(ConfigPath, Serialize(settings.Variables), "0600", "root:root", ct);
        var script = ScriptLibrary.Render("backup-install.sh",
            new Dictionary<string, string?> { ["ON_CALENDAR"] = $"*-*-* {settings.Time}:00" });
        await ThrowIfFailed(host.RunScriptAsync(script, ct: ct), "Installing the backups failed");
    }

    public async Task<string> PublicKeyAsync(CancellationToken ct = default) =>
        (await host.ReadFileAsync(PublicKeyPath, sudo: true, ct: ct))?.Trim() ?? "";

    /// <summary>Opens the repository, creating it the first time: proves destination, credentials and password.</summary>
    public Task InitAsync(CancellationToken ct = default) => RunnerAsync("init", "The destination could not be opened", ct);

    public async Task EnableScheduleAsync(bool enabled, CancellationToken ct = default) =>
        await ThrowIfFailed(host.RunAsync($"systemctl {(enabled ? "enable --now" : "disable --now")} dd-backup.timer", sudo: true, ct: ct),
            "Changing the schedule failed");

    public async Task<string> ScheduleAsync(CancellationToken ct = default) =>
        (await host.RunAsync("systemctl is-enabled --quiet dd-backup.timer && systemctl list-timers dd-backup.timer --no-pager --no-legend || echo off",
            sudo: true, stream: false, ct: ct)).Output.Trim();

    public Task RunNowAsync(CancellationToken ct = default) => RunnerAsync("run", "The backup failed", ct);

    public Task ListAsync(CancellationToken ct = default) => RunnerAsync("list", "Listing the backups failed", ct);

    public Task VerifyAsync(string snapshot, CancellationToken ct = default) =>
        RunnerAsync($"verify {Shell.Quote(snapshot)}", "Verifying the backup failed", ct);

    public Task RestoreAsync(string site, string snapshot, CancellationToken ct = default) =>
        RunnerAsync($"restore {Shell.Quote(site)} {Shell.Quote(snapshot)}", $"Restoring {site} failed", ct);

    public static bool IsValidSnapshot(string value) =>
        value == "latest" || (value.Length is >= 8 and <= 64 && value.All(char.IsAsciiHexDigitLower));

    public static bool IsValidTime(string value) =>
        TimeOnly.TryParseExact(value, "HH:mm", out _);

    /// <summary>One KEY='value' per line, quoted so that bash reads each value literally.</summary>
    public static string Serialize(IReadOnlyDictionary<string, string> values) =>
        "# Managed by DeployDotNet\n" + string.Concat(values.Select(v => $"{v.Key}={Shell.Quote(v.Value)}\n"));

    public static IReadOnlyDictionary<string, string> Parse(string content)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in content.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = line.IndexOf('=');
            if (line.StartsWith('#') || eq <= 0) continue;
            var value = line[(eq + 1)..].Trim();
            // The reverse of Shell.Quote.
            if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'') value = value[1..^1].Replace("'\"'\"'", "'");
            values[line[..eq]] = value;
        }
        return values;
    }

    // Written before every use, so an updated tool also updates the script the timer runs.
    private Task WriteRunnerAsync(CancellationToken ct) =>
        host.WriteFileAsync(RunnerPath, ScriptLibrary.Render("backup.sh"), "0750", "root:root", ct);

    private async Task RunnerAsync(string arguments, string error, CancellationToken ct)
    {
        await WriteRunnerAsync(ct);
        await ThrowIfFailed(host.RunAsync($"bash {RunnerPath} {arguments}", sudo: true, ct: ct), error);
    }

    private static async Task ThrowIfFailed(Task<CommandResult> command, string error)
    {
        var result = await command;
        if (!result.Success) throw new RemoteCommandException(error, result);
    }
}
