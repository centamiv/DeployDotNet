using System.Text;

namespace DeployDotNet.Infrastructure;

/// <summary>Minimal parser/writer for systemd EnvironmentFile (KEY=VALUE per line).</summary>
public static class EnvFile
{
    public static SortedDictionary<string, string> Parse(string? content)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(content)) return result;

        foreach (var raw in content.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            {
                value = value[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
            }
            result[key] = value;
        }
        return result;
    }

    public static string Serialize(IReadOnlyDictionary<string, string> values)
    {
        var sb = new StringBuilder("# Managed by DeployDotNet\n");
        foreach (var (key, value) in values)
        {
            var needsQuotes = value.Any(c => char.IsWhiteSpace(c) || c is '"' or '\\' or '\'' or '#');
            var v = needsQuotes ? "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"" : value;
            sb.Append(key).Append('=').Append(v).Append('\n');
        }
        return sb.ToString();
    }
}
