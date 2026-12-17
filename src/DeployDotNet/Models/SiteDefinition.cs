using System.Text.Json.Serialization;

namespace DeployDotNet.Models;

/// <summary>
/// Manifest of a site deployed on the server. The server is the source of truth:
/// it is stored in <c>/etc/deploydotnet/sites/&lt;name&gt;.json</c> (no secrets in here).
/// </summary>
public sealed class SiteDefinition
{
    /// <summary>Slug: lowercase letters, digits and dashes. Used for user, service and paths.</summary>
    public required string Name { get; set; }
    public List<string> Domains { get; set; } = [];

    public required string RepositoryUrl { get; set; }
    public string Branch { get; set; } = "main";

    /// <summary>Path of the .csproj to publish, relative to the repository root.</summary>
    public required string ProjectPath { get; set; }

    /// <summary>.NET channel used to build, e.g. "10.0" or "11.0".</summary>
    public string DotnetChannel { get; set; } = "10.0";

    /// <summary>Port Kestrel listens on (loopback only, nginx proxies to it).</summary>
    public int InternalPort { get; set; }

    public string AspNetCoreEnvironment { get; set; } = "Production";
    public string HealthCheckPath { get; set; } = "/";
    public int KeepReleases { get; set; } = 5;

    /// <summary>
    /// Folders, relative to the published app, that the app writes to (e.g. App_Data). Each release links
    /// them to the same folder under <see cref="SharedPath"/>, so their content survives deploys.
    /// </summary>
    public List<string> PersistentFolders { get; set; } = [];

    public DatabaseKind Database { get; set; } = DatabaseKind.None;
    public string? DatabaseName { get; set; }
    public string? DatabaseUser { get; set; }

    /// <summary>The site got a Redis connection string (ConnectionStrings__Redis).</summary>
    public bool UseRedis { get; set; }

    public bool EnableHttps { get; set; }
    public string? LetsEncryptEmail { get; set; }
    public bool HttpsCertificateIssued { get; set; }

    /// <summary>Entry dll detected from the publish output (e.g. MyApp.dll).</summary>
    public string? EntryAssembly { get; set; }
    public string? CurrentRelease { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastDeployedAt { get; set; }

    // ---- Derived names / paths (not serialized) ----
    [JsonIgnore] public string ServiceName => $"dd-{Name}";
    [JsonIgnore] public string SystemUser => $"dd-{Name}";
    [JsonIgnore] public string Root => $"/var/www/{Name}";
    [JsonIgnore] public string CurrentPath => $"{Root}/current";
    [JsonIgnore] public string SharedPath => $"{Root}/shared";
    [JsonIgnore] public string HomePath => $"/var/lib/deploydotnet/{Name}";
    [JsonIgnore] public string EnvFilePath => $"{RemotePaths.EnvDir}/{Name}.env";
    [JsonIgnore] public string UnitFilePath => $"/etc/systemd/system/{ServiceName}.service";
    [JsonIgnore] public string NginxConfPath => $"/etc/nginx/sites-available/{Name}.conf";
    [JsonIgnore] public string NginxEnabledPath => $"/etc/nginx/sites-enabled/{Name}.conf";
    [JsonIgnore] public string ManifestPath => $"{RemotePaths.SitesDir}/{Name}.json";
    [JsonIgnore] public string PrimaryDomain => Domains.FirstOrDefault() ?? "_";
}

public static partial class PersistentFolder
{
    public const int Max = 10;

    /// <summary>A relative path made of plain names: no leading '/', no '.' or '..' segments.</summary>
    public static bool IsValid(string folder) =>
        folder.Length <= 100 && PathRegex().IsMatch(folder) &&
        folder.Split('/').All(part => part is not ("." or ".."));

    /// <summary>Parses a space/comma separated list; null if any entry is invalid.</summary>
    public static List<string>? Parse(string input)
    {
        var list = input.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(f => f.Trim('/')).Where(f => f.Length > 0).Distinct().ToList();
        return list.Count <= Max && list.All(IsValid) && !Overlap(list) ? list : null;
    }

    /// <summary>True if one folder contains another (App_Data and App_Data/db): they would clash.</summary>
    public static bool Overlap(IReadOnlyList<string> list) =>
        list.Any(a => list.Any(b => a != b && b.StartsWith(a + "/", StringComparison.Ordinal)));

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z0-9._-]+(/[A-Za-z0-9._-]+)*$")]
    private static partial System.Text.RegularExpressions.Regex PathRegex();
}

public static class RemotePaths
{
    public const string ConfigRoot = "/etc/deploydotnet";
    public const string SitesDir = ConfigRoot + "/sites";
    public const string EnvDir = ConfigRoot + "/env";
    public const string SecretsDir = ConfigRoot + "/secrets";
}
