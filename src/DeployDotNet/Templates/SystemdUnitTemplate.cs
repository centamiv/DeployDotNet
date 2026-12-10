using DeployDotNet.Models;

namespace DeployDotNet.Templates;

/// <summary>
/// systemd unit following "Host ASP.NET Core on Linux with Nginx" (Microsoft Learn),
/// plus sandboxing directives. Kestrel listens on loopback only; nginx is the edge.
/// </summary>
public static class SystemdUnitTemplate
{
    public static string Render(SiteDefinition site)
    {
        var entry = site.EntryAssembly ?? throw new InvalidOperationException("EntryAssembly non noto: esegui prima una build.");
        var after = site.Database switch
        {
            DatabaseKind.PostgreSql => "network-online.target postgresql.service",
            DatabaseKind.MariaDb => "network-online.target mariadb.service",
            _ => "network-online.target",
        };

        // Behind nginx with TLS, UseHttpsRedirection needs to know the public HTTPS port.
        var httpsPort = site.EnableHttps && site.HttpsCertificateIssued
            ? "Environment=ASPNETCORE_HTTPS_PORT=443"
            : "# HTTPS not enabled: ASPNETCORE_HTTPS_PORT not set";

        return $"""
            # Managed by DeployDotNet - do not edit by hand, changes will be overwritten.
            [Unit]
            Description=ASP.NET Core app {site.Name}
            After={after}
            Wants=network-online.target

            [Service]
            WorkingDirectory={site.CurrentPath}
            ExecStart=/usr/bin/dotnet {site.CurrentPath}/{entry}
            Restart=always
            RestartSec=10
            # ASP.NET Core shuts down gracefully on SIGINT/SIGTERM
            KillSignal=SIGINT
            TimeoutStopSec=90
            SyslogIdentifier={site.ServiceName}
            User={site.SystemUser}
            Group={site.SystemUser}

            Environment=ASPNETCORE_ENVIRONMENT={site.AspNetCoreEnvironment}
            Environment=ASPNETCORE_URLS=http://127.0.0.1:{site.InternalPort}
            # Honour X-Forwarded-For/Proto from nginx (safe: Kestrel is bound to loopback)
            Environment=ASPNETCORE_FORWARDEDHEADERS_ENABLED=true
            Environment=DOTNET_NOLOGO=true
            Environment=DOTNET_CLI_TELEMETRY_OPTOUT=true
            Environment=DEPLOY_SHARED_PATH={site.SharedPath}
            {httpsPort}
            # Secrets (connection strings, API keys): root-only file, read by systemd
            EnvironmentFile={site.EnvFilePath}

            # Sandboxing (MemoryDenyWriteExecute is deliberately absent: it breaks the .NET JIT)
            UMask=0027
            NoNewPrivileges=true
            CapabilityBoundingSet=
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
            # HOME holds the Data Protection key ring (~/.aspnet/DataProtection-Keys)
            ReadWritePaths={site.HomePath} {site.SharedPath}

            [Install]
            WantedBy=multi-user.target
            """;
    }
}
