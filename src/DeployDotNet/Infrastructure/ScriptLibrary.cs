using System.Reflection;
using System.Text;

namespace DeployDotNet.Infrastructure;

/// <summary>
/// Bash scripts are embedded resources (Scripts/*.sh). Parameters are passed as
/// shell-quoted variables prepended to the script body.
/// </summary>
public static class ScriptLibrary
{
    public static string Render(string name, IReadOnlyDictionary<string, string?>? variables = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("#!/usr/bin/env bash");
        sb.AppendLine("set -euo pipefail");
        sb.AppendLine("export DEBIAN_FRONTEND=noninteractive");
        // No terminal behind us: an unexpected prompt (dpkg conffile, debconf) must fail, not hang.
        sb.AppendLine("exec </dev/null");
        sb.AppendLine("export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1");
        if (variables is not null)
        {
            foreach (var (key, value) in variables)
            {
                sb.AppendLine($"{key}={Shell.Quote(value ?? string.Empty)}");
            }
        }
        sb.AppendLine(Load("common.sh"));
        sb.AppendLine(Load(name));
        return sb.ToString();
    }

    private static string Load(string name)
    {
        var asm = Assembly.GetExecutingAssembly();
        var resource = $"DeployDotNet.Scripts.{name}";
        using var stream = asm.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Script non trovato: {resource}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
