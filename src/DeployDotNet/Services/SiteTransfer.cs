using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Providers;

namespace DeployDotNet.Services;

/// <summary>Export of site configurations to a local JSON file, and their validation on import.</summary>
public static partial class SiteTransfer
{
    public static async Task<SiteExportFile> ExportAsync(
        SiteManager manager, IReadOnlyList<SiteDefinition> sites, bool includeEnvironment, string server, CancellationToken ct = default)
    {
        var file = new SiteExportFile
        {
            Server = server,
            FormatVersion = SiteExportFile.VersionFor(sites),
            ToolVersion = typeof(SiteTransfer).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
        };
        foreach (var site in sites)
        {
            var managed = SiteProviders.For(site).ManagedEnvKeys(site);
            SortedDictionary<string, string>? env = null;
            if (includeEnvironment)
            {
                env = new SortedDictionary<string, string>(StringComparer.Ordinal);
                foreach (var (k, v) in await manager.ReadEnvAsync(site, ct))
                    if (!managed.Contains(k)) env[k] = v;
            }
            file.Sites.Add(new ExportedSite { Site = site, Environment = env });
        }
        return file;
    }

    /// <summary>Writes the file readable only by the current user (it may hold secrets).</summary>
    public static void Save(SiteExportFile file, string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (dir is not null) Directory.CreateDirectory(dir);

        var tmp = path + ".tmp";
        File.WriteAllText(tmp, "");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.WriteAllText(tmp, JsonSerializer.Serialize(file, Json.Options));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>
    /// Reads and validates an export file. Every value ends up in shell scripts, systemd units or
    /// nginx config, so a file edited by hand is checked as strictly as the wizard's input.
    /// </summary>
    public static SiteExportFile Load(string path)
    {
        if (!File.Exists(path)) throw new InvalidOperationException($"File not found: {path}");

        SiteExportFile? file;
        try
        {
            file = JsonSerializer.Deserialize<SiteExportFile>(File.ReadAllText(path), Json.Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"The file is not valid JSON: {ex.Message}");
        }

        if (file is null || file.Format != SiteExportFile.FormatName)
            throw new InvalidOperationException("The file is not a DeployDotNet export.");
        if (file.FormatVersion > SiteExportFile.CurrentFormatVersion)
            throw new InvalidOperationException(
                $"The file was created by a newer version of DeployDotNet ({file.ToolVersion}): update the tool.");
        if (file.Sites.Count == 0)
            throw new InvalidOperationException("The file contains no sites.");

        var problems = new List<string>();
        foreach (var (entry, i) in file.Sites.Select((s, i) => (s, i)))
        {
            var label = entry.Site?.Name is { Length: > 0 } n ? n : $"site #{i + 1}";
            if (entry.Site is null) { problems.Add($"{label}: configuration missing"); continue; }
            problems.AddRange(Validate(entry.Site, entry.Environment).Select(p => $"{label}: {p}"));
        }
        var duplicates = file.Sites.Where(s => s.Site is not null).GroupBy(s => s.Site.Name).Where(g => g.Count() > 1).Select(g => g.Key);
        problems.AddRange(duplicates.Select(d => $"{d}: present more than once"));

        if (problems.Count > 0)
            throw new InvalidOperationException("The file contains invalid values:\n  " + string.Join("\n  ", problems));
        return file;
    }

    public static IEnumerable<string> Validate(SiteDefinition s, IReadOnlyDictionary<string, string>? env)
    {
        if (!Shell.SlugRegex().IsMatch(s.Name ?? "")) yield return "invalid name";
        if (s.Domains is not { Count: > 0 } || !s.Domains.All(d => Shell.DomainRegex().IsMatch(d)))
            yield return "invalid domains";
        if (!IsValidRepositoryUrl(s.RepositoryUrl)) yield return "invalid repository URL";
        if (!GitRefRegex().IsMatch(s.Branch ?? "") || s.Branch!.Contains("..")) yield return "invalid branch";
        if (!HealthPathRegex().IsMatch(s.HealthCheckPath ?? "")) yield return "invalid health check path";
        if (s.KeepReleases is < 2 or > 50) yield return "invalid number of releases to keep (2-50)";
        if (s.PersistentFolders is { } pf && (pf.Count > PersistentFolder.Max || !pf.All(PersistentFolder.IsValid) || PersistentFolder.Overlap(pf)))
            yield return "invalid persistent folders";
        if (s.SystemPackages is { } sp && (sp.Count > Requirements.Max || !sp.All(Requirements.IsValidPackage)))
            yield return "invalid Ubuntu packages";
        if (s.PostgresExtensions is { } pe && (pe.Count > Requirements.Max || !pe.All(Requirements.IsValidExtension) ||
                                               pe.Count > 0 && s.Database != DatabaseKind.PostgreSql))
            yield return "invalid PostgreSQL extensions";
        if (s.MaxUploadMb is < 0 or > UploadLimit.MaxMb) yield return "invalid upload size";
        if (!Enum.IsDefined(s.Database)) yield return "invalid database";
        if (s.Database != DatabaseKind.None && (!IsValidDbIdentifier(s.DatabaseName) || !IsValidDbIdentifier(s.DatabaseUser)))
            yield return "invalid database name or user";
        if (s.EnableHttps && !EmailRegex().IsMatch(s.LetsEncryptEmail ?? "")) yield return "invalid Let's Encrypt email";

        if (s.SharesWith is { } owner && (!Shell.SlugRegex().IsMatch(owner) || owner == s.Name)) yield return "invalid site to share data with";
        if (s.Access is { } access && !access.IsValid()) yield return "invalid password protection";

        if (SiteProviders.All.FirstOrDefault(p => p.Kind == s.Kind) is not { } provider) yield return "unknown site type";
        else foreach (var problem in provider.Validate(s)) yield return problem;

        foreach (var (k, v) in env ?? new Dictionary<string, string>())
        {
            if (!Shell.EnvKeyRegex().IsMatch(k)) yield return $"invalid variable '{k}'";
            else if (v is null || v.Contains('\n') || v.Contains('\r') || v.Contains('\0')) yield return $"invalid value for {k} (line breaks are not allowed)";
        }
    }

    /// <summary>Same rule as the wizard: a slug where '_' stands for '-'.</summary>
    public static bool IsValidDbIdentifier(string? v) => v is not null && Shell.SlugRegex().IsMatch(v.Replace('_', '-'));

    public static bool IsValidRepositoryUrl(string? v) =>
        v is not null && !v.Any(char.IsWhiteSpace) && !v.Contains('\'')
        && (v.StartsWith("git@", StringComparison.Ordinal) || v.StartsWith("ssh://", StringComparison.Ordinal)
            || v.StartsWith("https://", StringComparison.Ordinal));

    /// <summary>
    /// The definition to create from an exported one: same configuration, none of the state of the
    /// old server (release, port, certificate).
    /// </summary>
    public static SiteDefinition ForImport(SiteDefinition s)
    {
        var site = new SiteDefinition
        {
            Name = s.Name,
            Domains = [.. s.Domains.Select(d => d.ToLowerInvariant()).Distinct()],
            RepositoryUrl = s.RepositoryUrl,
            Branch = s.Branch,
            Kind = s.Kind,
            SharesWith = s.SharesWith,
            ProjectPath = s.ProjectPath,
            HealthCheckPath = s.HealthCheckPath,
            KeepReleases = s.KeepReleases,
            PersistentFolders = [.. s.PersistentFolders ?? []],
            SystemPackages = [.. s.SystemPackages ?? []],
            PostgresExtensions = [.. s.PostgresExtensions ?? []],
            MaxUploadMb = s.MaxUploadMb,
            Database = s.Database,
            DatabaseName = s.Database == DatabaseKind.None ? null : s.DatabaseName,
            DatabaseUser = s.Database == DatabaseKind.None ? null : s.DatabaseUser,
            UseRedis = s.UseRedis,
            EnableHttps = s.EnableHttps,
            LetsEncryptEmail = s.LetsEncryptEmail,
            Access = s.Access is null ? null : new AccessProtection { User = s.Access.User, OpenPaths = [.. s.Access.OpenPaths] },
        };
        SiteProviders.For(s).CopySettings(s, site);
        return site;
    }

    /// <summary>Default file name: deploydotnet-&lt;what&gt;-&lt;date&gt;.json in the user's home folder.</summary>
    public static string DefaultPath(string what) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            $"deploydotnet-{FileSafeRegex().Replace(what.ToLowerInvariant(), "-").Trim('-')}-{DateTime.Now:yyyyMMdd-HHmm}.json");

    /// <summary>
    /// A path as typed or dragged into the terminal: surrounding quotes, backslash-escaped spaces
    /// (macOS) and a leading ~ are handled.
    /// </summary>
    public static string NormalizePath(string input)
    {
        var p = input.Trim();
        if (p.Length >= 2 && (p[0] == '"' && p[^1] == '"' || p[0] == '\'' && p[^1] == '\'')) p = p[1..^1];
        if (!OperatingSystem.IsWindows()) p = EscapedCharRegex().Replace(p, "$1");
        if (p == "~" || p.StartsWith("~/", StringComparison.Ordinal))
            p = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + p[1..];
        return Path.GetFullPath(p);
    }

    [GeneratedRegex(@"^[A-Za-z0-9._/][A-Za-z0-9._/-]{0,199}$")]
    private static partial Regex GitRefRegex();

    [GeneratedRegex(@"^/[A-Za-z0-9._~/?=&%-]{0,200}$")]
    private static partial Regex HealthPathRegex();

    [GeneratedRegex(@"^[^\s@'""]+@[^\s@'""]+\.[^\s@'""]+$")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex FileSafeRegex();

    [GeneratedRegex(@"\\(.)")]
    private static partial Regex EscapedCharRegex();
}
