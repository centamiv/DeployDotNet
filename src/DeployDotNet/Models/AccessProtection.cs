using System.Text.RegularExpressions;

namespace DeployDotNet.Models;

/// <summary>
/// Username and password asked by nginx before anything reaches the site (HTTP basic authentication),
/// e.g. for a staging site. The password is not here: the server keeps only its hash, in
/// <see cref="SiteDefinition.AccessFilePath"/>.
/// </summary>
public sealed partial class AccessProtection
{
    public const int MaxOpenPaths = 20;
    public const int MinPasswordLength = 8;

    public required string User { get; set; }

    /// <summary>Paths, with everything below them, that stay open to everyone (webhooks).</summary>
    public List<string> OpenPaths { get; set; } = [];

    public bool IsValid() =>
        UserRegex().IsMatch(User ?? "") && OpenPaths is { Count: <= MaxOpenPaths } && OpenPaths.All(IsValidPath);

    /// <summary>Plain ASCII: browsers do not agree on how to send anything else.</summary>
    public static bool IsValidPassword(string v) => v.Length is >= MinPasswordLength and <= 128 && v.All(c => c is > ' ' and <= '~');

    /// <summary>Parses a space/comma separated list; null if any entry is invalid.</summary>
    public static List<string>? ParsePaths(string input)
    {
        var list = input.Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.TrimEnd('/')).Distinct().ToList();
        return list.Count <= MaxOpenPaths && list.All(IsValidPath) ? list : null;
    }

    // The root is refused: it would open the whole site.
    private static bool IsValidPath(string? path) =>
        path is { Length: <= 200 } && PathRegex().IsMatch(path) && path.Split('/').All(part => part is not ("." or ".."));

    [GeneratedRegex(@"^[A-Za-z0-9._@-]{1,64}\z")]
    public static partial Regex UserRegex();

    [GeneratedRegex(@"^(/[A-Za-z0-9._~-]+)+\z")]
    private static partial Regex PathRegex();
}
