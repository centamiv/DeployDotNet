using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DeployDotNet.Infrastructure;

public static partial class Shell
{
    /// <summary>Single-quotes a value for POSIX shells.</summary>
    public static string Quote(string value) => "'" + value.Replace("'", "'\"'\"'") + "'";

    [GeneratedRegex("^[a-z][a-z0-9-]{1,28}[a-z0-9]$")]
    public static partial Regex SlugRegex();

    [GeneratedRegex(@"^(?=.{1,253}$)([a-zA-Z0-9]([a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\.)+[a-zA-Z]{2,63}$")]
    public static partial Regex DomainRegex();

    /// <summary>A plain word: environment names and the like.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}\z")]
    public static partial Regex WordRegex();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    public static partial Regex EnvKeyRegex();

    /// <summary>
    /// Turns a configuration key (Smtp:Password) into its environment variable form
    /// (Smtp__Password): ':' is not allowed in variable names on Linux, and ASP.NET Core
    /// maps '__' back to ':'. Keys already in '__' form are returned unchanged.
    /// </summary>
    public static string ToEnvKey(string configKey) => configKey.Trim().Replace(":", "__");

    /// <summary>The configuration key an environment variable maps to (Smtp__Password → Smtp:Password).</summary>
    public static string ToConfigKey(string envKey) => envKey.Replace("__", ":");

    /// <summary>
    /// Splits a command line into arguments: single and double quotes group words, nothing else is
    /// special. Null if a quote is not closed.
    /// </summary>
    public static List<string>? SplitArguments(string commandLine)
    {
        var arguments = new List<string>();
        var current = new StringBuilder();
        var inArgument = false;
        char? quote = null;
        foreach (var c in commandLine)
        {
            if (quote is not null)
            {
                if (c == quote) quote = null; else current.Append(c);
            }
            else if (c is '"' or '\'') { quote = c; inArgument = true; }
            else if (!char.IsWhiteSpace(c)) { current.Append(c); inArgument = true; }
            else if (inArgument) { arguments.Add(current.ToString()); current.Clear(); inArgument = false; }
        }
        if (quote is not null) return null;
        if (inArgument) arguments.Add(current.ToString());
        return arguments;
    }

    /// <summary>Alphanumeric password: safe in connection strings, SQL literals and systemd env files.</summary>
    public static string GeneratePassword(int length = 32)
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        // SQL Server's password policy wants upper case, lower case and digits: guarantee all three.
        while (true)
        {
            var sb = new StringBuilder(length);
            for (var i = 0; i < length; i++) sb.Append(chars[RandomNumberGenerator.GetInt32(chars.Length)]);
            var pwd = sb.ToString();
            if (pwd.Any(char.IsUpper) && pwd.Any(char.IsLower) && pwd.Any(char.IsDigit)) return pwd;
        }
    }
}
