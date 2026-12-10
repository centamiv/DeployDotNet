namespace DeployDotNet.Models;

/// <summary>Connection data for a VPS. Stored locally in the user's config file.</summary>
public sealed class ServerProfile
{
    public required string Name { get; set; }
    public required string Host { get; set; }
    public int Port { get; set; } = 22;
    public required string User { get; set; }
    public required string PrivateKeyPath { get; set; }

    /// <summary>SHA256 fingerprint of the host key, pinned on first connection (TOFU).</summary>
    public string? HostKeyFingerprint { get; set; }

    public override string ToString() => $"{Name} ({User}@{Host}:{Port})";
}
