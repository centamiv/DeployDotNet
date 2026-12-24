using DeployDotNet.Infrastructure;
using Spectre.Console;

namespace DeployDotNet.Ui;

public static class UiHelpers
{
    public const string Back = "<- Back";

    public static void Header(string title) =>
        AnsiConsole.Write(new Rule($"[bold deepskyblue1]{Markup.Escape(title)}[/]").LeftJustified());

    public static void RemoteLine(string line) =>
        AnsiConsole.MarkupLine(line.StartsWith("==> ", StringComparison.Ordinal)
            ? $"[bold]{Markup.Escape(line)}[/]"
            : $"[grey]{Markup.Escape(line)}[/]");

    public static T Choose<T>(string title, IEnumerable<T> choices, Func<T, string>? display = null) where T : notnull
    {
        var prompt = new SelectionPrompt<T>().Title(title).PageSize(15).AddChoices(choices);
        if (display is not null) prompt.UseConverter(x => Markup.Escape(display(x)));
        return AnsiConsole.Prompt(prompt);
    }

    public static string Ask(string question, string? defaultValue = null, Func<string, bool>? validate = null, string? error = null)
    {
        var prompt = new TextPrompt<string>(question);
        if (defaultValue is not null) prompt.DefaultValue(defaultValue);
        if (validate is not null)
            prompt.Validate(v => validate(v) ? ValidationResult.Success() : ValidationResult.Error(error ?? "Invalid value"));
        return AnsiConsole.Prompt(prompt).Trim();
    }

    public static int AskNumber(string question, int defaultValue, int min, int max) =>
        AnsiConsole.Prompt(new TextPrompt<int>(question)
            .DefaultValue(defaultValue)
            .Validate(n => n >= min && n <= max ? ValidationResult.Success() : ValidationResult.Error($"Between {min} and {max}")));

    public static string AskSecret(string question) =>
        AnsiConsole.Prompt(new TextPrompt<string>(question).Secret());

    public static void Pause()
    {
        AnsiConsole.MarkupLine("[grey]Press any key to continue...[/]");
        Console.ReadKey(intercept: true);
    }

    /// <summary>Runs an operation, reporting remote failures without crashing the menu loop.</summary>
    public static async Task<bool> RunAsync(string title, Func<Task> action)
    {
        Header(title);
        try
        {
            await action();
            AnsiConsole.MarkupLine("[green]✔ Done[/]");
            return true;
        }
        catch (RemoteCommandException ex)
        {
            AnsiConsole.MarkupLine($"[red]✘ {Markup.Escape(ex.Message)}[/]");
            if (PersistentFolderHint.Detect(ex.Result.Output) is { } folder)
                AnsiConsole.MarkupLine($"[yellow]The app writes to {Markup.Escape(folder)} inside its release folder, which is read-only. " +
                                       $"Add {Markup.Escape(folder)} in Manage site → Settings → Persistent folders, then deploy again.[/]");
            return false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Renci.SshNet.Common.SshException)
        {
            AnsiConsole.MarkupLine($"[red]✘ {Markup.Escape(ex.Message)}[/]");
            return false;
        }
    }
}
