using DeployDotNet.Infrastructure;
using DeployDotNet.Providers;

namespace DeployDotNet.Services;

public sealed class ServerProvisioner(RemoteHost host)
{
    /// <summary>
    /// Base setup of the VPS, then the chosen runtime versions of each stack. Idempotent: can be re-run
    /// safely, and updates what is already there.
    /// </summary>
    public async Task ProvisionAsync(IReadOnlyDictionary<ISiteProvider, IReadOnlyList<string>> runtimes, CancellationToken ct = default)
    {
        await RunOrThrow(ScriptLibrary.Render("provision-server.sh"), "Server provisioning failed", ct);
        foreach (var (provider, versions) in runtimes)
        {
            if (versions.Count > 0)
                await RunOrThrow(provider.ProvisionScript(versions).Render(), $"Installing the {provider.DisplayName} runtime failed", ct);
        }
    }

    /// <summary>Installed runtime versions of a stack; empty if it is not (completely) installed.</summary>
    public async Task<IReadOnlyList<string>> InstalledRuntimesAsync(ISiteProvider provider, CancellationToken ct = default)
    {
        var r = await host.RunAsync(provider.InstalledRuntimesCommand.ReplaceLineEndings("\n"), stream: false, ct: ct);
        return r.Success
            ? r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];
    }

    public async Task<string> StatusAsync(CancellationToken ct = default)
    {
        const string system = """
            echo "OS:      $(. /etc/os-release && echo "$PRETTY_NAME")"
            echo "Uptime:  $(uptime -p)"
            echo "Disk /:  $(df -h / | awk 'NR==2 {print $3" used of "$2" ("$5")"}')"
            echo "RAM:     $(free -h | awk '/Mem:/ {print $3" used of "$2}')"
            echo "nginx:   $(command -v nginx >/dev/null && nginx -v 2>&1 | sed 's/.*\///' || echo 'not installed')"
            """;
        const string services = """
            for u in postgresql mariadb mssql-server redis-server; do
              if systemctl list-unit-files "$u.service" >/dev/null 2>&1; then printf '%-13s %s\n' "$u:" "$(systemctl is-active "$u" 2>/dev/null || true)"; fi
            done
            """;
        var command = string.Join('\n', [system, .. SiteProviders.All.Select(p => p.StatusCommand), services]).ReplaceLineEndings("\n");
        return (await host.RunAsync(command, stream: false, ct: ct)).Output;
    }

    private async Task RunOrThrow(string script, string error, CancellationToken ct)
    {
        var result = await host.RunScriptAsync(script, ct: ct);
        if (!result.Success) throw new RemoteCommandException(error, result);
    }
}
