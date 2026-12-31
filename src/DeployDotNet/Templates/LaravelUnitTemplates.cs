using DeployDotNet.Models;
using DeployDotNet.Providers;

namespace DeployDotNet.Templates;

/// <summary>
/// systemd units of a Laravel site: <c>dd-&lt;site&gt;.service</c> is FrankenPHP, every other process is
/// <c>dd-&lt;site&gt;.&lt;process&gt;.service</c>. Site names cannot contain dots, so the names of two
/// sites never overlap. systemd does what Laravel's documentation leaves to Supervisor.
/// </summary>
public static class LaravelUnitTemplates
{
    private const string Php = "/usr/bin/php-zts";

    public static IReadOnlyList<UnitFile> Render(SiteDefinition site)
    {
        var o = LaravelEnvironment.Options(site);
        var units = new List<UnitFile> { Web(site, o) };

        if (o.Scheduler) units.Add(Artisan(site, "scheduler", "scheduler", "schedule:work", stopSeconds: 120));
        if (o.Horizon) units.Add(Artisan(site, "horizon", "Horizon", "horizon", stopSeconds: 120));
        foreach (var q in o.QueueWorkers)
        {
            var command = "queue:work" + (q.Connection is null ? "" : " " + q.Connection) +
                          $" --name={q.Name} --queue={q.Queues} --tries={q.Tries} --timeout={q.Timeout} --memory={q.MemoryMb}" +
                          " --sleep=3 --max-time=3600";
            // The worker finishes its current job before stopping: give it at least the job timeout.
            units.Add(Artisan(site, "queue-" + q.Name, $"queue worker {q.Name}", command, q.Processes, q.Timeout + 30));
        }
        if (o.Reverb) units.Add(Artisan(site, "reverb", "Reverb", $"reverb:start --host=127.0.0.1 --port={o.ReverbPort}", files: 65536));
        if (o.InertiaSsr) units.Add(Artisan(site, "ssr", "Inertia SSR", "inertia:start-ssr"));
        if (o.Pulse) units.Add(Artisan(site, "pulse-check", "Pulse check", "pulse:check"));
        if (o.Pulse && o.PulseRedisIngest) units.Add(Artisan(site, "pulse-work", "Pulse ingest", "pulse:work"));
        if (o.Nightwatch) units.Add(Artisan(site, "nightwatch", "Nightwatch agent", $"nightwatch:agent --listen-on=127.0.0.1:{o.NightwatchPort}"));
        foreach (var p in o.CustomProcesses)
            units.Add(Artisan(site, "custom-" + p.Name, p.Name, p.Command, p.Processes, 60));
        return units;
    }

    private static UnitFile Web(SiteDefinition site, LaravelOptions o)
    {
        var name = site.ServiceName + ".service";
        // Octane starts FrankenPHP itself. No admin API (see CaddyfileTemplate); Octane still checks that
        // its admin port is free, and 1 always is.
        var start = o.Server == LaravelServer.Octane
            ? $"""
               Type=exec
               ExecStart={Php} artisan octane:frankenphp --host=127.0.0.1 --port={site.InternalPort} --admin-port=1 --workers={(o.OctaneWorkers == 0 ? "auto" : o.OctaneWorkers)} --max-requests={o.OctaneMaxRequests} --caddyfile={site.CurrentPath}/bootstrap/octane.Caddyfile --log-level=WARN
               """
            : $"""
               Type=notify
               ExecStart=/usr/bin/frankenphp run --config {site.CaddyfilePath}
               """;
        return new UnitFile(name, Unit(site, "web (FrankenPHP)", start, stopSeconds: 30, files: 65536,
            // The package gives this capability to /usr/bin/frankenphp (setcap in its postinst).
            capabilities: "CAP_NET_BIND_SERVICE"), [name]);
    }

    private static UnitFile Artisan(
        SiteDefinition site, string id, string description, string command, int processes = 1, int stopSeconds = 30, int? files = null)
    {
        // SIGTERM goes to the main process only (KillMode=mixed): it stops its children, or lets them finish.
        var content = Unit(site, description, $"""
            Type=exec
            ExecStart={Php} artisan {command}
            KillMode=mixed
            """, stopSeconds, files);
        var name = $"{site.ServiceName}.{id}";
        return processes == 1
            ? new UnitFile($"{name}.service", content, [$"{name}.service"])
            : new UnitFile($"{name}@.service", content, [.. Enumerable.Range(1, processes).Select(i => $"{name}@{i}.service")]);
    }

    // The empty entry before ':' keeps the server's folder; the site's one is read after it, and wins.
    private static string PhpSettings(SiteDefinition site) =>
        site.MaxUploadMb == 0 ? "" : $"\nEnvironment=PHP_INI_SCAN_DIR=:{site.PhpIniDir}";

    private static string Unit(SiteDefinition site, string description, string start, int stopSeconds, int? files, string capabilities = "")
    {
        var after = "network-online.target" + site.Database switch
        {
            DatabaseKind.PostgreSql => " postgresql.service",
            DatabaseKind.MariaDb => " mariadb.service",
            DatabaseKind.SqlServer => " mssql-server.service",
            _ => "",
        } + (site.UseRedis ? " redis-server.service" : "");

        return $"""
            # Managed by DeployDotNet - do not edit by hand, changes will be overwritten.
            [Unit]
            Description=Laravel app {site.Name}: {description}
            After={after}
            Wants=network-online.target
            # Keep trying: a database that is down for a while must not stop the site for good
            StartLimitIntervalSec=0

            [Service]
            WorkingDirectory={site.CurrentPath}
            {start}
            Restart=always
            RestartSec=5
            TimeoutStopSec={stopSeconds}
            SyslogIdentifier=%N
            User={site.SystemUser}
            Group={site.SystemUser}
            {(files is null ? "# Default limit on open files" : $"LimitNOFILE={files}")}{PhpSettings(site)}

            # Settings derived by the tool, then the site's variables and secrets, which win
            EnvironmentFile={site.DefaultsFilePath}
            EnvironmentFile={site.EnvFilePath}
            # Only the build needs the Composer credentials
            UnsetEnvironment=COMPOSER_AUTH

            {SystemdSandbox.Render(site, capabilities)}

            [Install]
            WantedBy=multi-user.target
            """;
    }
}
