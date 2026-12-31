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

    /// <summary>What the site is built with: selects its provider.</summary>
    public SiteKind Kind { get; set; } = SiteKind.DotNet;

    public required string RepositoryUrl { get; set; }
    public string Branch { get; set; } = "main";

    /// <summary>
    /// What to deploy, relative to the repository root: the .csproj for .NET, the folder with
    /// <c>artisan</c> for Laravel (<c>.</c> for the root).
    /// </summary>
    public required string ProjectPath { get; set; }

    /// <summary>
    /// Name of the site whose data this one uses, for a second app of the same project (a back office next to the
    /// public site): same database, files, encryption key and system user. Null for a site of its own.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SharesWith { get; set; }

    /// <summary>Laravel settings; null for other kinds.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LaravelOptions? Laravel { get; set; }

    /// <summary>.NET channel used to build, e.g. "10.0" or "11.0".</summary>
    public string DotnetChannel { get; set; } = "10.0";

    /// <summary>Port the web process listens on (loopback only, nginx proxies to it).</summary>
    public int InternalPort { get; set; }

    public string AspNetCoreEnvironment { get; set; } = "Production";
    public string HealthCheckPath { get; set; } = "/";
    public int KeepReleases { get; set; } = 5;

    /// <summary>
    /// Folders, relative to the app, that the app writes to (e.g. App_Data). Each release links
    /// them to the same folder under <see cref="SharedPath"/>, so their content survives deploys.
    /// </summary>
    public List<string> PersistentFolders { get; set; } = [];

    /// <summary>Ubuntu packages the app needs on the server (e.g. ffmpeg): missing ones are installed at every deploy.</summary>
    public List<string> SystemPackages { get; set; } = [];

    /// <summary>
    /// PostgreSQL extensions of the site's database, created by the administrator at every deploy: some (postgis)
    /// cannot be created by the app's own user, so its migrations would fail.
    /// </summary>
    public List<string> PostgresExtensions { get; set; } = [];

    /// <summary>Largest file the site accepts, in MB; 0 keeps the default (<see cref="UploadLimit.DefaultMb"/>).</summary>
    public int MaxUploadMb { get; set; }

    public DatabaseKind Database { get; set; } = DatabaseKind.None;
    public string? DatabaseName { get; set; }
    public string? DatabaseUser { get; set; }

    /// <summary>The site got the credentials of the local Redis.</summary>
    public bool UseRedis { get; set; }

    public bool EnableHttps { get; set; }
    public string? LetsEncryptEmail { get; set; }
    public bool HttpsCertificateIssued { get; set; }

    /// <summary>Username and password in front of the site; null if it is open to everyone.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AccessProtection? Access { get; set; }

    /// <summary>Entry dll detected from the publish output (e.g. MyApp.dll).</summary>
    public string? EntryAssembly { get; set; }
    public string? CurrentRelease { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastDeployedAt { get; set; }

    // ---- Derived names / paths (not serialized) ----
    [JsonIgnore] public string ServiceName => $"dd-{Name}";
    [JsonIgnore] public string SystemUser => $"dd-{SharesWith ?? Name}";
    [JsonIgnore] public string Root => $"/var/www/{Name}";
    [JsonIgnore] public string CurrentPath => $"{Root}/current";
    [JsonIgnore] public string SharedPath => $"{Root}/shared";
    /// <summary>Persistent files of the site this one shares data with.</summary>
    [JsonIgnore] public string? SharesWithPath => SharesWith is null ? null : $"/var/www/{SharesWith}/shared";
    [JsonIgnore] public string HomePath => $"/var/lib/deploydotnet/{Name}";
    [JsonIgnore] public string EnvFilePath => $"{RemotePaths.EnvDir}/{Name}.env";
    /// <summary>Variables the tool derives from this manifest (no secrets); <see cref="EnvFilePath"/> overrides them.</summary>
    [JsonIgnore] public string DefaultsFilePath => $"{RemotePaths.EnvDir}/{Name}.defaults.env";
    [JsonIgnore] public string UnitFilePath => $"/etc/systemd/system/{ServiceName}.service";
    [JsonIgnore] public string CaddyfilePath => $"{RemotePaths.FrankenPhpDir}/{Name}.Caddyfile";
    /// <summary>PHP settings of this site alone, read besides the server's ones.</summary>
    [JsonIgnore] public string PhpIniDir => $"{RemotePaths.PhpDir}/{Name}";
    [JsonIgnore] public string PhpIniPath => $"{PhpIniDir}/site.ini";
    /// <summary>Password file of <see cref="Access"/>, read by nginx.</summary>
    [JsonIgnore] public string AccessFilePath => $"{RemotePaths.AccessDir}/{Name}";
    [JsonIgnore] public string NginxConfPath => $"/etc/nginx/sites-available/{Name}.conf";
    [JsonIgnore] public string NginxEnabledPath => $"/etc/nginx/sites-enabled/{Name}.conf";
    [JsonIgnore] public string ManifestPath => $"{RemotePaths.SitesDir}/{Name}.json";
    [JsonIgnore] public string PrimaryDomain => Domains.FirstOrDefault() ?? "_";

    /// <summary>Loopback ports this site holds.</summary>
    [JsonIgnore]
    public IEnumerable<int> UsedPorts =>
        new[] { InternalPort, Laravel?.ReverbPort ?? 0, Laravel?.NightwatchPort ?? 0 }.Where(p => p > 0);
}

/// <summary>Names of <see cref="SiteDefinition.SystemPackages"/> and <see cref="SiteDefinition.PostgresExtensions"/>.</summary>
public static partial class Requirements
{
    public const int Max = 20;

    public static bool IsValidPackage(string name) => PackageRegex().IsMatch(name);

    public static bool IsValidExtension(string name) => ExtensionRegex().IsMatch(name);

    /// <summary>Parses a space/comma separated list; null if any entry is invalid.</summary>
    public static List<string>? Parse(string input, Func<string, bool> isValid)
    {
        var list = input.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
        return list.Count <= Max && list.All(isValid) ? list : null;
    }

    // Debian package names; the first character keeps them from being read as options of apt-get.
    [System.Text.RegularExpressions.GeneratedRegex(@"^[a-z0-9][a-z0-9+.-]{1,99}\z")]
    private static partial System.Text.RegularExpressions.Regex PackageRegex();

    [System.Text.RegularExpressions.GeneratedRegex(@"^[a-z][a-z0-9_-]{0,62}\z")]
    private static partial System.Text.RegularExpressions.Regex ExtensionRegex();
}

public static class UploadLimit
{
    public const int DefaultMb = 30;
    public const int MaxMb = 4096;

    /// <summary>Size of a whole request: the files of a form plus its other fields.</summary>
    public static int RequestMb(SiteDefinition site) => site.MaxUploadMb == 0 ? DefaultMb : site.MaxUploadMb + 10;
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

    /// <summary>True if a folder is, or lies inside or above, one that the stack already keeps.</summary>
    public static bool Clash(IReadOnlyList<string> builtIn, IReadOnlyList<string> list) =>
        builtIn.Any(list.Contains) || Overlap([.. builtIn, .. list]);

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z0-9._-]+(/[A-Za-z0-9._-]+)*$")]
    private static partial System.Text.RegularExpressions.Regex PathRegex();
}

public static class RemotePaths
{
    public const string ConfigRoot = "/etc/deploydotnet";
    public const string SitesDir = ConfigRoot + "/sites";
    public const string EnvDir = ConfigRoot + "/env";
    public const string SecretsDir = ConfigRoot + "/secrets";
    public const string FrankenPhpDir = ConfigRoot + "/frankenphp";
    public const string AccessDir = ConfigRoot + "/access";
    public const string PhpDir = ConfigRoot + "/php";
    public const string SystemdDir = "/etc/systemd/system";
}
