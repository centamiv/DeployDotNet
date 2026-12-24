using DeployDotNet.Models;

namespace DeployDotNet.Templates;

/// <summary>Sandboxing common to every service of every site.</summary>
public static class SystemdSandbox
{
    // MemoryDenyWriteExecute is deliberately absent: it breaks the JIT of .NET, PHP and Node.
    // HOME holds what the runtime keeps for itself (for .NET the Data Protection key ring).
    /// <param name="capabilities">Capabilities a binary of the service carries as file attributes: the kernel refuses to run it
    /// if they are outside the bounding set. NoNewPrivileges keeps the service from actually getting them.</param>
    public static string Render(SiteDefinition site, string capabilities = "") => $"""
        # Sandboxing (no MemoryDenyWriteExecute: it breaks JIT compilers)
        UMask=0027
        NoNewPrivileges=true
        CapabilityBoundingSet={capabilities}
        AmbientCapabilities=
        PrivateTmp=true
        PrivateDevices=true
        ProtectSystem=strict
        ProtectHome=true
        ProtectProc=invisible
        ProtectClock=true
        ProtectHostname=true
        ProtectKernelTunables=true
        ProtectKernelModules=true
        ProtectKernelLogs=true
        ProtectControlGroups=true
        RestrictSUIDSGID=true
        RestrictNamespaces=true
        RestrictRealtime=true
        RestrictAddressFamilies=AF_UNIX AF_INET AF_INET6 AF_NETLINK
        RemoveIPC=true
        LockPersonality=true
        SystemCallArchitectures=native
        SystemCallFilter=@system-service
        SystemCallErrorNumber=EPERM
        ReadWritePaths={site.HomePath} {site.SharedPath}{(site.SharesWithPath is { } shared ? $" {shared}\n# The user belongs to the other site, and so does its default home\nEnvironment=HOME={site.HomePath}" : "")}
        """;
}
