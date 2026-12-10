using DeployDotNet.Infrastructure;

namespace DeployDotNet.Services;

public sealed class ServerProvisioner(RemoteHost host)
{
    public static readonly string[] SupportedChannels = ["10.0", "11.0"];

    /// <summary>Base setup of the VPS. Idempotent: can be re-run safely.</summary>
    public async Task ProvisionAsync(IEnumerable<string> dotnetChannels, bool postgres, bool mariadb, CancellationToken ct = default)
    {
        var script = ScriptLibrary.Render("provision-server.sh", new Dictionary<string, string?>
        {
            ["DOTNET_CHANNELS"] = string.Join(' ', dotnetChannels),
            ["INSTALL_POSTGRES"] = postgres ? "1" : "0",
            ["INSTALL_MARIADB"] = mariadb ? "1" : "0",
        });
        await RunOrThrow(script, "Provisioning del server fallito", ct);
    }

    public async Task<string> StatusAsync(CancellationToken ct = default)
    {
        const string cmd = """
            echo "OS:      $(. /etc/os-release && echo "$PRETTY_NAME")"
            echo "Uptime:  $(uptime -p)"
            echo "Disco /: $(df -h / | awk 'NR==2 {print $3" usati su "$2" ("$5")"}')"
            echo "RAM:     $(free -h | awk '/Mem:/ {print $3" usati su "$2}')"
            echo "nginx:   $(command -v nginx >/dev/null && nginx -v 2>&1 | sed 's/.*\///' || echo 'non installato')"
            echo ".NET SDK:"; (dotnet --list-sdks 2>/dev/null || echo 'non installato') | sed 's/^/  /'
            echo "PostgreSQL: $(systemctl is-active postgresql 2>/dev/null || true)"
            echo "MariaDB:    $(systemctl is-active mariadb 2>/dev/null || true)"
            """;
        return (await host.RunAsync(cmd, stream: false, ct: ct)).Output;
    }

    private async Task RunOrThrow(string script, string error, CancellationToken ct)
    {
        var result = await host.RunScriptAsync(script, ct: ct);
        if (!result.Success) throw new RemoteCommandException(error, result);
    }
}
