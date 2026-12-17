using DeployDotNet.Infrastructure;

namespace DeployDotNet.Services;

public sealed class ServerProvisioner(RemoteHost host)
{
    public static readonly string[] SupportedChannels = ["10.0", "11.0"];

    /// <summary>Base setup of the VPS. Idempotent: can be re-run safely.</summary>
    public async Task ProvisionAsync(IEnumerable<string> dotnetChannels, CancellationToken ct = default)
    {
        var script = ScriptLibrary.Render("provision-server.sh", new Dictionary<string, string?>
        {
            ["DOTNET_CHANNELS"] = string.Join(' ', dotnetChannels),
        });
        await RunOrThrow(script, "Server provisioning failed", ct);
    }

    public async Task<string> StatusAsync(CancellationToken ct = default)
    {
        const string cmd = """
            echo "OS:      $(. /etc/os-release && echo "$PRETTY_NAME")"
            echo "Uptime:  $(uptime -p)"
            echo "Disk /:  $(df -h / | awk 'NR==2 {print $3" used of "$2" ("$5")"}')"
            echo "RAM:     $(free -h | awk '/Mem:/ {print $3" used of "$2}')"
            echo "nginx:   $(command -v nginx >/dev/null && nginx -v 2>&1 | sed 's/.*\///' || echo 'not installed')"
            echo ".NET SDK:"; (dotnet --list-sdks 2>/dev/null || echo 'not installed') | sed 's/^/  /'
            if [ -x /opt/deploydotnet/dotnet/dotnet ]; then
              echo ".NET SDK for global.json (build only):"; /opt/deploydotnet/dotnet/dotnet --list-sdks 2>/dev/null | sed 's/^/  /'
            fi
            for u in postgresql mariadb mssql-server redis-server; do
              if systemctl list-unit-files "$u.service" >/dev/null 2>&1; then printf '%-13s %s\n' "$u:" "$(systemctl is-active "$u" 2>/dev/null || true)"; fi
            done
            """;
        return (await host.RunAsync(cmd, stream: false, ct: ct)).Output;
    }

    private async Task RunOrThrow(string script, string error, CancellationToken ct)
    {
        var result = await host.RunScriptAsync(script, ct: ct);
        if (!result.Success) throw new RemoteCommandException(error, result);
    }
}
