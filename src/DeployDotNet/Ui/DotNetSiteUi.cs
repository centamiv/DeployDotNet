using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Providers;
using DeployDotNet.Services;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

public sealed class DotNetSiteUi : ISiteUi
{
    private static IEnumerable<string> Channels => SiteProviders.For(SiteKind.DotNet).RuntimeVersions.Select(v => v.Id);

    public SiteKind Kind => SiteKind.DotNet;
    public string DefaultHealthPath => "/";
    public string RedisHint => "adds ConnectionStrings:Redis";
    public string WithoutDatabase(SiteDefinition site) => "None";
    public string PersistentFoldersHelp => "Folders the app writes to (e.g. App_Data for SQLite, wwwroot/uploads), relative to the app.";

    public string? UploadParent(SiteDefinition site) => site.PersistentFolders.FirstOrDefault();

    public void AskProject(SiteDefinition site)
    {
        site.ProjectPath = Ask("Path of the .csproj in the repo (e.g. src/Web/Web.csproj):",
            validate: DotNetProvider.IsValidProjectPath,
            error: "Relative path of a .csproj file (e.g. src/Web/Web.csproj)");
        site.DotnetChannel = Choose(".NET SDK", Channels);
        site.AspNetCoreEnvironment = AskEnvironment(site);
    }

    private static string AskEnvironment(SiteDefinition site) =>
        Ask("ASPNETCORE_ENVIRONMENT:", site.AspNetCoreEnvironment, Shell.WordRegex().IsMatch, "Letters, digits, '.', '_' and '-'");

    public Task AskFeaturesAsync(SiteDefinition site, IDictionary<string, string> environment, ServiceManager services) => Task.CompletedTask;

    public IEnumerable<(string Label, string Value)> Summary(SiteDefinition s) =>
    [
        ("Project", s.ProjectPath),
        (".NET", $"{s.DotnetChannel}   Environment: {s.AspNetCoreEnvironment}"),
    ];

    public IReadOnlyList<SiteAction> Settings(SiteDefinition site) =>
    [
        new("Project (.csproj)", async ctx =>
        {
            site.ProjectPath = await ChooseProjectAsync(ctx.Manager, site);
            return ChangeEffect.Deploy;
        }, site.ProjectPath),
        new(".NET SDK", _ =>
        {
            site.DotnetChannel = Choose(".NET SDK", Channels);
            return Task.FromResult(ChangeEffect.Deploy);
        }, site.DotnetChannel),
        new("ASPNETCORE_ENVIRONMENT", _ =>
        {
            site.AspNetCoreEnvironment = AskEnvironment(site);
            return Task.FromResult(ChangeEffect.Restart);
        }, site.AspNetCoreEnvironment),
    ];

    /// <summary>Lets the user pick a .csproj found in the repository, or type a path.</summary>
    private static async Task<string> ChooseProjectAsync(SiteManager manager, SiteDefinition site)
    {
        const string manual = "Enter it manually...";
        var projects = await manager.ListRepositoryFilesAsync(site, ["*.csproj"]);
        if (projects.Count > 0)
        {
            var picked = Choose("Project to publish (from the repository)", projects.Append(manual));
            if (picked != manual) return picked;
        }
        return Ask("Path of the .csproj in the repo:", site.ProjectPath,
            DotNetProvider.IsValidProjectPath, "Relative path of a .csproj file");
    }

    public IReadOnlyList<SiteAction> Actions(SiteDefinition site) => [];

    public string EnvHelp => "You can write the key as the app reads it (e.g. Smtp:Password): it is saved as Smtp__Password.";
    public string ToEnvKey(string key) => Shell.ToEnvKey(key);
    public string? ToAppKey(string envKey) => Shell.ToConfigKey(envKey);
    public IReadOnlyDictionary<string, string> DefaultVariables(SiteDefinition site) => new Dictionary<string, string>();
    public bool NeedsDeploy(string envKey) => false;
}
