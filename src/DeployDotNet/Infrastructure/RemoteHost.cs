using System.Text;
using DeployDotNet.Models;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace DeployDotNet.Infrastructure;

public sealed record CommandResult(int ExitCode, string Output)
{
    public bool Success => ExitCode == 0;
}

/// <summary>
/// SSH session on the VPS. Privileged work is done by uploading a bash script via SFTP
/// and running it with sudo (no fragile command-line escaping).
/// </summary>
public sealed class RemoteHost : IDisposable
{
    private readonly SshClient _ssh;
    private readonly SftpClient _sftp;
    private string? _sudoPassword;

    public ServerProfile Profile { get; }

    /// <summary>Called for each output line of streamed commands.</summary>
    public Action<string>? OnOutput { get; set; }

    private RemoteHost(ServerProfile profile, SshClient ssh, SftpClient sftp)
    {
        Profile = profile;
        _ssh = ssh;
        _sftp = sftp;
    }

    /// <param name="confirmHostKey">Called on first connection with the SHA256 fingerprint; return true to trust it.</param>
    /// <param name="askPassphrase">Called if the private key is encrypted.</param>
    public static async Task<RemoteHost> ConnectAsync(
        ServerProfile profile,
        Func<string, bool> confirmHostKey,
        Func<string> askPassphrase,
        CancellationToken ct = default)
    {
        var keyPath = ExpandHome(profile.PrivateKeyPath);
        PrivateKeyFile key;
        try
        {
            key = new PrivateKeyFile(keyPath);
        }
        catch (SshPassPhraseNullOrEmptyException)
        {
            key = new PrivateKeyFile(keyPath, askPassphrase());
        }

        var info = new ConnectionInfo(profile.Host, profile.Port, profile.User, new PrivateKeyAuthenticationMethod(profile.User, key))
        {
            Timeout = TimeSpan.FromSeconds(20),
        };

        void VerifyHostKey(object? _, HostKeyEventArgs e)
        {
            var fp = e.FingerPrintSHA256;
            if (profile.HostKeyFingerprint is null)
            {
                e.CanTrust = confirmHostKey(fp);
                if (e.CanTrust) profile.HostKeyFingerprint = fp;
            }
            else
            {
                e.CanTrust = string.Equals(profile.HostKeyFingerprint, fp, StringComparison.Ordinal);
            }
        }

        // Keep-alives stop NATs and firewalls from silently dropping a connection that sits quiet
        // during long steps (package downloads, builds), and let a dead link surface as an error.
        var ssh = new SshClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
        var sftp = new SftpClient(info) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
        ssh.HostKeyReceived += VerifyHostKey;
        sftp.HostKeyReceived += VerifyHostKey;
        try
        {
            await ssh.ConnectAsync(ct);
            await sftp.ConnectAsync(ct);
        }
        catch
        {
            ssh.Dispose();
            sftp.Dispose();
            throw;
        }
        return new RemoteHost(profile, ssh, sftp);
    }

    /// <summary>Makes sure sudo works: passwordless, or asks for the password once (kept in memory only).</summary>
    public async Task EnsureSudoAsync(Func<string> askPassword, CancellationToken ct = default)
    {
        if ((await RunAsync("sudo -n true", stream: false, ct: ct)).Success) return;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            _sudoPassword = askPassword();
            if ((await ExecuteRawAsync("sudo -S -p '' -v", stream: false, sudoInput: true, ct)).Success) return;
        }
        _sudoPassword = null;
        throw new InvalidOperationException("Could not obtain sudo privileges.");
    }

    private string SudoPrefix => _sudoPassword is null ? "sudo -n " : "sudo -S -p '' ";

    /// <summary>Runs a command as the login user (or with sudo). stderr is merged into stdout.</summary>
    public async Task<CommandResult> RunAsync(string command, bool sudo = false, bool stream = true, CancellationToken ct = default)
    {
        var text = sudo ? $"{SudoPrefix}bash -c {Shell.Quote(command)}" : command;
        return await ExecuteRawAsync(text, stream, sudoInput: sudo, ct);
    }

    private async Task<CommandResult> ExecuteRawAsync(string text, bool stream, bool sudoInput, CancellationToken ct)
    {
        using var cmd = _ssh.CreateCommand($"{{ {text} ; }} 2>&1");
        cmd.CommandTimeout = Timeout.InfiniteTimeSpan;
        var execution = cmd.ExecuteAsync(ct);

        // sudo -S reads the password from stdin; closing the stream sends EOF.
        using (var input = cmd.CreateInputStream())
        {
            if (sudoInput && _sudoPassword is not null)
            {
                var bytes = Encoding.UTF8.GetBytes(_sudoPassword + "\n");
                await input.WriteAsync(bytes, ct);
            }
        }

        var output = new StringBuilder();
        using (var reader = new StreamReader(cmd.OutputStream, Encoding.UTF8))
        {
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                output.AppendLine(line);
                if (stream) OnOutput?.Invoke(line);
            }
        }

        await execution;
        return new CommandResult(cmd.ExitStatus ?? -1, output.ToString());
    }

    /// <summary>Uploads a script to a private temp file in the login user's home, runs it and deletes it.</summary>
    public async Task<CommandResult> RunScriptAsync(string script, bool sudo = true, bool stream = true, CancellationToken ct = default)
    {
        var path = await UploadPrivateAsync(script, ".sh", ct);
        var run = (sudo ? SudoPrefix : "") + $"bash {Shell.Quote(path)}";
        var text = $"{run}; rc=$?; rm -f {Shell.Quote(path)}; exit $rc";
        return await ExecuteRawAsync(text, stream, sudoInput: sudo, ct);
    }

    /// <summary>
    /// Uploads content to a new file in the login user's home, made 0600 before any byte is
    /// written (scripts and env files may contain secrets). Returns the remote path.
    /// </summary>
    private async Task<string> UploadPrivateAsync(string content, string extension, CancellationToken ct)
    {
        var path = $"{_sftp.WorkingDirectory}/.dd-{Guid.NewGuid():N}{extension}";
        var bytes = Encoding.UTF8.GetBytes(content.ReplaceLineEndings("\n"));
        try
        {
            await using var stream = await _sftp.OpenAsync(path, FileMode.CreateNew, FileAccess.Write, ct);
            // SSH.NET expects the octal digits as a decimal number: 600 means rw-------.
            _sftp.ChangePermissions(path, 600);
            await stream.WriteAsync(bytes, ct);
        }
        catch
        {
            try { _sftp.DeleteFile(path); } catch (Exception) { /* best effort */ }
            throw;
        }
        return path;
    }

    /// <summary>
    /// Uploads a folder as a compressed archive to a private file in the login user's home. Returns the remote path:
    /// the caller deletes it.
    /// </summary>
    /// <param name="progress">Called with the bytes sent and the total.</param>
    public async Task<string> UploadArchiveAsync(FolderArchive folder, Action<long, long>? progress = null, CancellationToken ct = default)
    {
        // A local file first: the SFTP client is fast only when it reads from a stream by itself.
        await using var archive = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None,
            81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        await folder.WriteAsync(archive, ct);
        archive.Position = 0;
        var total = archive.Length;

        var path = await UploadPrivateAsync("", ".tar.gz", ct);
        try
        {
            await Task.Run(() => _sftp.UploadFile(archive, path, canOverride: true, sent => progress?.Invoke((long)sent, total)), ct);
        }
        catch
        {
            DeleteUploaded(path);
            throw;
        }
        return path;
    }

    /// <summary>Deletes a file of the login user, if it is still there.</summary>
    public void DeleteUploaded(string path)
    {
        try { _sftp.DeleteFile(path); } catch (Exception) { /* best effort */ }
    }

    /// <summary>Writes a file as root with the given owner and mode (atomic replace).</summary>
    public async Task WriteFileAsync(string remotePath, string content, string mode = "0644", string owner = "root:root", CancellationToken ct = default)
    {
        var tmp = await UploadPrivateAsync(content, ".tmp", ct);

        var target = Shell.Quote(remotePath);
        var script = $"""
            set -euo pipefail
            install -D -m {mode} -o {owner.Split(':')[0]} -g {owner.Split(':')[1]} {Shell.Quote(tmp)} {target}.dd-new
            mv -f {target}.dd-new {target}
            rm -f {Shell.Quote(tmp)}
            """;
        var result = await RunScriptAsync(script, sudo: true, stream: false, ct);
        if (!result.Success)
        {
            throw new RemoteCommandException($"Writing {remotePath} failed", result);
        }
    }

    /// <summary>Reads a file (with sudo if needed). Returns null if it does not exist.</summary>
    public async Task<string?> ReadFileAsync(string remotePath, bool sudo = false, CancellationToken ct = default)
    {
        var p = Shell.Quote(remotePath);
        var result = await RunAsync($"if [ -f {p} ]; then cat {p}; else exit 44; fi", sudo, stream: false, ct);
        if (result.ExitCode == 44) return null;
        if (!result.Success) throw new RemoteCommandException($"Reading {remotePath} failed", result);
        return result.Output;
    }

    internal static string ExpandHome(string path) =>
        path.StartsWith("~/", StringComparison.Ordinal)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..])
            : path;

    public void Dispose()
    {
        _sudoPassword = null;
        if (_sftp.IsConnected) _sftp.Disconnect();
        if (_ssh.IsConnected) _ssh.Disconnect();
        _sftp.Dispose();
        _ssh.Dispose();
    }
}

public sealed class RemoteCommandException(string message, CommandResult result)
    : Exception($"{message} (exit {result.ExitCode})")
{
    public CommandResult Result { get; } = result;
}
