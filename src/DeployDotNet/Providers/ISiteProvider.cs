using DeployDotNet.Infrastructure;
using DeployDotNet.Models;

namespace DeployDotNet.Providers;

/// <summary>
/// Everything that depends on what a site is built with. SiteManager owns the flow common to all sites
/// (user, clone, releases, health check, nginx, certificate) and asks the provider for the rest:
/// how to build, which variables and services the app needs, how the runtime is installed.
/// To support another stack: implement this and <c>ISiteUi</c>, and register both.
/// </summary>
public interface ISiteProvider
{
    SiteKind Kind { get; }

    /// <summary>Name of the stack for the user, e.g. ".NET (ASP.NET Core / Blazor)".</summary>
    string DisplayName { get; }

    /// <summary>Short description of the site's stack for tables, e.g. ".NET 10.0".</summary>
    string Describe(SiteDefinition site);

    // ---- runtime on the server ----

    /// <summary>Runtime versions that provisioning can install; the first one is the default.</summary>
    IReadOnlyList<RuntimeVersion> RuntimeVersions { get; }

    /// <summary>True if several versions can live side by side on the same server.</summary>
    bool SideBySideRuntimes { get; }

    /// <summary>Prints the ids of the installed runtime versions, one per line.</summary>
    string InstalledRuntimesCommand { get; }

    /// <summary>Prints the lines of "Server status" about this stack.</summary>
    string StatusCommand { get; }

    /// <summary>Installs (or updates) the given runtime versions.</summary>
    ScriptCall ProvisionScript(IReadOnlyList<string> versions);

    /// <summary>The version to install for this site, or null if one of the installed ones is fine.</summary>
    string? MissingRuntime(SiteDefinition site, IReadOnlyCollection<string> installed);

    // ---- manifest ----

    /// <summary>Checks the provider's part of a manifest read from an export file.</summary>
    IEnumerable<string> Validate(SiteDefinition site);

    /// <summary>Copies the provider's settings (not the state of the old server) to a manifest being imported.</summary>
    void CopySettings(SiteDefinition from, SiteDefinition to);

    /// <summary>False until a build has produced what the systemd units need.</summary>
    bool CanRun(SiteDefinition site);

    // ---- environment ----

    /// <summary>Credentials the tool generates on each server: never exported, recreated on import.</summary>
    IReadOnlySet<string> ManagedEnvKeys(SiteDefinition site);

    /// <summary>Secrets two sites need in common to read each other's data (see <see cref="SiteDefinition.SharesWith"/>).</summary>
    IReadOnlyList<string> SharedSecretKeys { get; }

    IReadOnlyDictionary<string, string> DatabaseEnvironment(SiteDefinition site, string password);
    IReadOnlyDictionary<string, string> RedisEnvironment(string password);

    /// <summary>Prefixes of the keys the site keeps in Redis, deleted together with it.</summary>
    IReadOnlyList<string> RedisKeyPrefixes(SiteDefinition site);

    /// <summary>Adds the secrets the app cannot run without. Returns true if something was added.</summary>
    bool EnsureSecrets(SiteDefinition site, IDictionary<string, string> environment);

    /// <summary>What a change of the main domain, or of HTTPS, requires.</summary>
    AddressUse AddressUse(SiteDefinition site);

    // ---- release ----

    /// <summary>Folders the app always writes to, besides the site's own <see cref="SiteDefinition.PersistentFolders"/>.</summary>
    IReadOnlyList<string> BuiltInPersistentFolders { get; }

    /// <summary>
    /// Fetches the sources and creates a release. The script prints <c>DD_RELEASE=&lt;id&gt;</c>, plus the
    /// markers <see cref="ApplyBuildResult"/> reads.
    /// </summary>
    ScriptCall BuildScript(SiteDefinition site, IReadOnlyDictionary<string, string> environment);

    /// <summary>Records in the manifest what the build found. Returns true if the services must be rewritten.</summary>
    bool ApplyBuildResult(SiteDefinition site, Func<string, string?> marker);

    /// <summary>
    /// Script defining <c>prepare_release &lt;release folder&gt;</c>, run before a release is (re)started,
    /// with its variables. Null if the stack needs nothing.
    /// </summary>
    ScriptCall? ReleaseHook(SiteDefinition site, bool migrate);

    // ---- services ----

    /// <summary>systemd units of the site. The first one is the web process, <see cref="SiteDefinition.ServiceName"/>.</summary>
    IReadOnlyList<UnitFile> Units(SiteDefinition site);

    /// <summary>Other root-owned configuration files the units need (no secrets).</summary>
    IReadOnlyList<ConfigFile> ConfigFiles(SiteDefinition site);

    /// <summary>Directives inside the nginx <c>server</c> block that serves the site.</summary>
    string NginxServerBody(SiteDefinition site);
}

/// <summary>Where an app holds its own public address.</summary>
public enum AddressUse
{
    /// <summary>Nowhere: it takes it from the request.</summary>
    None,

    /// <summary>In its variables: a restart updates it.</summary>
    Environment,

    /// <summary>Also in compiled assets: it takes a deploy.</summary>
    Build,
}

public sealed record RuntimeVersion(string Id, string Label);

/// <summary>An embedded script with its variables. <paramref name="Includes"/> are prepended to it.</summary>
public sealed record ScriptCall(string Name, IReadOnlyDictionary<string, string?> Variables, params string[] Includes)
{
    public string Render() => ScriptLibrary.Render(Name, Variables, Includes);
}

/// <summary>
/// A systemd unit file and the units to enable from it: the file itself, or the instances of a
/// template (<c>name@.service</c>).
/// </summary>
public sealed record UnitFile(string FileName, string Content, IReadOnlyList<string> Units)
{
    public string Path => $"{RemotePaths.SystemdDir}/{FileName}";
}

public sealed record ConfigFile(string Path, string Content, string Mode = "0644");

public static class SiteProviders
{
    public static readonly IReadOnlyList<ISiteProvider> All = [new DotNetProvider(), new LaravelProvider()];

    public static ISiteProvider For(SiteKind kind) =>
        All.FirstOrDefault(p => p.Kind == kind)
        ?? throw new InvalidOperationException($"Unsupported site type: {kind}. Update DeployDotNet.");

    public static ISiteProvider For(SiteDefinition site) => For(site.Kind);
}
