namespace DeployDotNet.Models;

/// <summary>
/// File written by "Export": the configuration of one or more sites, to restore them on the same
/// server or move them to another one. It holds no deploy keys (each server generates its own), no
/// database data and no credentials of the local database or Redis (recreated on import).
/// </summary>
public sealed class SiteExportFile
{
    public const string FormatName = "deploydotnet-sites";
    public const int CurrentFormatVersion = 2;

    /// <summary>
    /// 2 when a site is not .NET or is password protected (older tools would publish it open) or shares its data, so that tools
    /// before 1.5 refuse the file; otherwise 1, which they can read.
    /// </summary>
    public static int VersionFor(IEnumerable<SiteDefinition> sites) => sites.All(s => s.Kind == SiteKind.DotNet && s is { Access: null, SharesWith: null }) ? 1 : CurrentFormatVersion;

    public string Format { get; set; } = FormatName;
    public int FormatVersion { get; set; } = CurrentFormatVersion;
    public string? ToolVersion { get; set; }
    public DateTimeOffset ExportedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Profile name and host of the server the sites came from (informational).</summary>
    public string? Server { get; set; }

    public List<ExportedSite> Sites { get; set; } = [];
}

public sealed class ExportedSite
{
    public required SiteDefinition Site { get; set; }

    /// <summary>
    /// Environment variables and secrets, in clear text, without the managed credentials.
    /// Null when the export was made without them.
    /// </summary>
    public SortedDictionary<string, string>? Environment { get; set; }
}
