using System.Text.RegularExpressions;
using DeployDotNet.Models;

namespace DeployDotNet.Ui;

/// <summary>
/// Recognises an app that tried to write inside its (read-only) release folder, and suggests the
/// folder to make persistent.
/// </summary>
public static partial class PersistentFolderHint
{
    /// <summary>The folder to make persistent (e.g. App_Data), or null if the output shows no such failure.</summary>
    public static string? Detect(string output)
    {
        var match = WriteFailureRegex().Matches(output).Concat(PhpWriteFailureRegex().Matches(output)).MaxBy(m => m.Index);
        if (match is null) return null;

        var parts = match.Groups["path"].Value.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        // Part of every release, not data; storage/ is always persistent already.
        if (parts[0] is "bootstrap" or "vendor" or "storage") return null;
        // A single segment with a dot is most likely a file in the app root: nothing to link there.
        if (parts.Length == 1 && parts[0].Contains('.')) return null;
        // wwwroot and public hold the static assets of each release: only a subfolder can be persistent.
        var take = parts[0].Equals("wwwroot", StringComparison.OrdinalIgnoreCase) || parts[0] == "public" ? 2 : 1;
        if (parts.Length < take) return null;
        var folder = string.Join('/', parts.Take(take));
        if (take == 2 && parts.Length == 2 && parts[1].Contains('.')) return null;
        return PersistentFolder.IsValid(folder) ? folder : null;
    }

    [GeneratedRegex(@"(?:Read-only file system|Access to the path '?)[^']*'?\s*:?\s*'?/var/www/[a-z0-9-]+/releases/[^/']+/(?<path>[^'\s]+)'")]
    private static partial Regex WriteFailureRegex();

    // file_put_contents(/path): Failed to open stream: ...   |   Unable to create a directory at /path.
    [GeneratedRegex(@"(?:\(|directory at )/var/www/[a-z0-9-]+/(?:releases/[^/\s]+|current)/(?<path>[^)\s,]+?)(?:\): Failed to open stream: (?:Read-only file system|Permission denied)|\.(?=\s|$))")]
    private static partial Regex PhpWriteFailureRegex();
}
