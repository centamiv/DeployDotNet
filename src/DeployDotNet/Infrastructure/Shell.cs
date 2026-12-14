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
