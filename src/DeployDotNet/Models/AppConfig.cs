namespace DeployDotNet.Models;

/// <summary>Local configuration of the tool (servers only: site manifests live on the server).</summary>
public sealed class AppConfig
{
    public List<ServerProfile> Servers { get; set; } = [];
    public string? LastServer { get; set; }
}
