using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Providers;
using DeployDotNet.Services;
using Spectre.Console;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

/// <summary>Copies a folder of this computer into the site's persistent files.</summary>
public static class UploadFolderUi
{
    public static async Task RunAsync(SiteManager manager, SiteDefinition site)
    {
        Header($"Upload a folder — {site.Name}");
        AnsiConsole.MarkupLine("[grey]Copies the content of a local folder, subfolders included, to the site's shared folder, which survives deploys.[/]");

        var local = LocalPath(AnsiConsole.Prompt(new TextPrompt<string>("Local folder (empty to cancel):")
            .AllowEmpty()
            .Validate(v => v.Trim().Length == 0 || Directory.Exists(LocalPath(v)) ? ValidationResult.Success() : ValidationResult.Error("Folder not found"))));
        if (local.Length == 0) return;

        FolderArchive folder;
        try { folder = new FolderArchive(local); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine($"[red]✘ {Markup.Escape(ex.Message)}[/]");
            return;
        }
        if (folder.SkippedLinks > 0)
            AnsiConsole.MarkupLine($"[yellow]Symbolic links are not uploaded: {folder.SkippedLinks} skipped.[/]");
        if (folder.FileCount == 0) { AnsiConsole.MarkupLine("[yellow]The folder has no files to upload.[/]"); return; }

        var destination = Ask("Destination folder, relative to the app:", DefaultDestination(site, local),
            v => PersistentFolder.IsValid(Normalize(v)), "Relative path: letters, digits, '.', '_', '-' and '/', no '..'").Pipe(Normalize);

        AnsiConsole.MarkupLine($"{folder.FileCount} files, {Size(folder.TotalBytes)} → [bold]{Markup.Escape($"{site.SharedPath}/{destination}")}[/]");
        if (SiteManager.PersistentFolderOf(site, destination) is null)
            AnsiConsole.MarkupLine($"[yellow]{Markup.Escape(destination)} is not in a persistent folder: the app finds the files only at the full path above, not inside its own folder.[/]");
        if (site.Kind == SiteKind.Laravel && $"{destination}/".StartsWith("storage/app/public/", StringComparison.Ordinal))
            AnsiConsole.MarkupLine("[yellow]Files in storage/app/public can be downloaded by anyone, under /storage.[/]");

        const string replace = "Upload, replacing files with the same name", keep = "Upload, keeping the files already there";
        var choice = Choose("Files on the server that are not in the local folder are never deleted.", [replace, keep, Back]);
        if (choice == Back) return;

        await UiHelpers.RunAsync($"Uploading to {site.Name}", () => AnsiConsole.Progress()
            .Columns(new TaskDescriptionColumn(), new ProgressBarColumn(), new PercentageColumn(), new TransferSpeedColumn(), new RemainingTimeColumn())
            .StartAsync(async ctx =>
            {
                var task = ctx.AddTask("Preparing");
                await manager.UploadFolderAsync(site, folder, destination, overwrite: choice == replace, (sent, total) =>
                {
                    task.Description = sent < total ? "Uploading" : "Extracting";
                    task.MaxValue = total;
                    task.Value = sent;
                });
            }));
    }

    private static string DefaultDestination(SiteDefinition site, string local)
    {
        var name = new string([.. Path.GetFileName(Path.TrimEndingDirectorySeparator(local))
            .Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '-')]);
        if (!PersistentFolder.IsValid(name)) name = "upload";
        return SiteUis.For(site).UploadParent(site) is { } parent ? $"{parent}/{name}" : name;
    }

    private static string Normalize(string v) => v.Trim().TrimEnd('/');

    /// <summary>A path as typed, or as a terminal writes it when a folder is dropped on it (quoted or escaped).</summary>
    private static string LocalPath(string typed)
    {
        var path = typed.Trim();
        if (path.Length == 0) return "";
        if (path.Length > 1 && path[0] is '"' or '\'' && path[^1] == path[0]) path = path[1..^1];
        else if (!OperatingSystem.IsWindows() && !Directory.Exists(path)) path = path.Replace("\\", "");
        return path.Length == 0 ? "" : Path.GetFullPath(RemoteHost.ExpandHome(path));
    }

    private static string Size(long bytes) => bytes < 1024 * 1024
        ? $"{Math.Max(1, bytes / 1024)} KB"
        : $"{bytes / (1024.0 * 1024):0.#} MB";
}
