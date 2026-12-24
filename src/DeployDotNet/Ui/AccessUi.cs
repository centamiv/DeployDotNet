using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Services;
using Spectre.Console;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

/// <summary>Username and password in front of a site, whatever it is built with.</summary>
public static class AccessUi
{
    public static string Describe(SiteDefinition site) => site.Access is not { } a ? "off"
        : $"on, user {a.User}{(a.OpenPaths.Count > 0 ? $", open: {string.Join(" ", a.OpenPaths)}" : "")}";

    /// <summary>Asks for the credentials and the open paths, and records them in the site. Returns the password.</summary>
    public static string AskNew(SiteDefinition site)
    {
        var user = AskUser(site.Access?.User ?? site.Name);
        var password = AskPassword();
        site.Access = new AccessProtection { User = user, OpenPaths = AskOpenPaths(site.Access?.OpenPaths ?? []) };
        return password;
    }

    private static string AskUser(string current) =>
        Ask("Username:", current, AccessProtection.UserRegex().IsMatch, "Letters, digits, '.', '_', '@' and '-'");

    public static string AskPassword()
    {
        var typed = AnsiConsole.Prompt(new TextPrompt<string>("Password (empty to generate one):").Secret().AllowEmpty()
            .Validate(v => v.Length == 0 || AccessProtection.IsValidPassword(v)
                ? ValidationResult.Success()
                : ValidationResult.Error($"At least {AccessProtection.MinPasswordLength} letters, digits and symbols, without spaces or accents")));
        if (typed.Length > 0) return typed;

        var generated = Shell.GeneratePassword(20);
        AnsiConsole.MarkupLine($"Password: [bold]{generated}[/]  [yellow](write it down: the server keeps only its hash)[/]");
        return generated;
    }

    private static List<string> AskOpenPaths(List<string> current)
    {
        AnsiConsole.MarkupLine("[grey]Webhooks and API clients that send their own Authorization header cannot get past the password: " +
                               "list here the paths to leave open (e.g. /stripe/webhook /api).[/]");
        var answer = Ask(current.Count == 0
                ? "Open paths (space separated, - for none):"
                : "Open paths (space separated, - to protect everything):",
            current.Count == 0 ? "-" : string.Join(' ', current),
            v => v.Trim() == "-" || AccessProtection.ParsePaths(v) is not null, "Paths such as /webhooks, not the whole site (/)");
        return answer == "-" ? [] : AccessProtection.ParsePaths(answer)!;
    }

    public static async Task RunAsync(SiteManager manager, SiteDefinition site)
    {
        const string turnOn = "Turn on", password = "Change username and password", paths = "Change the open paths", turnOff = "Turn off";
        Header($"Password protection — {site.Name}");
        AnsiConsole.MarkupLine($"Now: [bold]{Markup.Escape(Describe(site))}[/]");
        if (!site.HttpsCertificateIssued)
            AnsiConsole.MarkupLine("[yellow]The site has no HTTPS: the password would travel in clear text.[/]");

        switch (Choose("Action", site.Access is null ? [turnOn, Back] : new[] { password, paths, turnOff, Back }))
        {
            case turnOn:
                var created = AskNew(site);
                await UiHelpers.RunAsync("Protecting the site", () => manager.ProtectAsync(site, created));
                break;
            case password:
                site.Access!.User = AskUser(site.Access.User);
                var changed = AskPassword();
                await UiHelpers.RunAsync("Changing the credentials", () => manager.ProtectAsync(site, changed));
                break;
            case paths:
                site.Access!.OpenPaths = AskOpenPaths(site.Access.OpenPaths);
                await UiHelpers.RunAsync("Updating the open paths", () => manager.ProtectAsync(site));
                break;
            case turnOff:
                if (AnsiConsole.Confirm($"Open {Markup.Escape(site.PrimaryDomain)} to everyone?", false))
                    await UiHelpers.RunAsync("Removing the protection", () => manager.UnprotectAsync(site));
                break;
        }
    }
}
