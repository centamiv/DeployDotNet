using DeployDotNet.Models;
using DeployDotNet.Services;

namespace DeployDotNet.Ui;

/// <summary>
/// The questions and menu entries that depend on what a site is built with: the interactive
/// counterpart of <see cref="Providers.ISiteProvider"/>.
/// </summary>
public interface ISiteUi
{
    SiteKind Kind { get; }

    string DefaultHealthPath { get; }

    /// <summary>What connecting Redis gives the app, e.g. "adds ConnectionStrings:Redis".</summary>
    string RedisHint { get; }

    /// <summary>What a site without one of the server's databases uses, for the summary.</summary>
    string WithoutDatabase(SiteDefinition site);

    /// <summary>Help shown before asking for the persistent folders.</summary>
    string PersistentFoldersHelp { get; }

    /// <summary>Where an uploaded folder goes unless the user says otherwise, relative to the app; null for no preference.</summary>
    string? UploadParent(SiteDefinition site);

    /// <summary>New site: what to build and how.</summary>
    void AskProject(SiteDefinition site);

    /// <summary>New site, once database and Redis are known: processes and other features.</summary>
    /// <param name="environment">Variables to start with: add here the ones the answers imply.</param>
    Task AskFeaturesAsync(SiteDefinition site, IDictionary<string, string> environment, ServiceManager services);

    /// <summary>The stack's lines of the summary panel.</summary>
    IEnumerable<(string Label, string Value)> Summary(SiteDefinition site);

    /// <summary>The stack's entries in "Settings".</summary>
    IReadOnlyList<SiteAction> Settings(SiteDefinition site);

    /// <summary>The stack's entries in the site menu.</summary>
    IReadOnlyList<SiteAction> Actions(SiteDefinition site);

    // ---- environment variables ----

    string EnvHelp { get; }

    /// <summary>The variable for a key as typed by the user.</summary>
    string ToEnvKey(string key);

    /// <summary>How the app names that variable, or null if the name is the same.</summary>
    string? ToAppKey(string envKey);

    /// <summary>Variables the tool sets by itself and the site's own ones override.</summary>
    IReadOnlyDictionary<string, string> DefaultVariables(SiteDefinition site);

    /// <summary>True if the variable is compiled into the release: a restart is not enough.</summary>
    bool NeedsDeploy(string envKey);
}

/// <summary>What a change to the manifest needs to take effect.</summary>
public enum ChangeEffect
{
    /// <summary>Nothing changed: discard.</summary>
    None,

    /// <summary>Only saving it.</summary>
    Save,

    /// <summary>Rewrite the services and restart the site.</summary>
    Restart,

    /// <summary>A deploy, now or later: until then the site keeps running as it is.</summary>
    Deploy,

    /// <summary>A deploy right now: the active release cannot run with the new settings.</summary>
    DeployNow,
}

/// <summary>A menu entry that may change the manifest it was created for.</summary>
public sealed record SiteAction(string Label, Func<SiteUiContext, Task<ChangeEffect>> RunAsync, string? Value = null)
{
    public override string ToString() => Value is null ? Label : $"{Label}: {Value}";
}

public sealed record SiteUiContext(SiteManager Manager, ServiceManager Services);

public static class SiteUis
{
    private static readonly IReadOnlyList<ISiteUi> All = [new DotNetSiteUi(), new LaravelSiteUi()];

    public static ISiteUi For(SiteKind kind) =>
        All.FirstOrDefault(u => u.Kind == kind)
        ?? throw new InvalidOperationException($"Unsupported site type: {kind}. Update DeployDotNet.");

    public static ISiteUi For(SiteDefinition site) => For(site.Kind);
}
