using System.Text.RegularExpressions;

namespace DeployDotNet.Models;

public enum LaravelServer
{
    /// <summary>FrankenPHP boots the application on every request, like PHP-FPM. Works with any app.</summary>
    Classic,

    /// <summary>Laravel Octane: FrankenPHP workers keep the application in memory between requests.</summary>
    Octane,
}

/// <summary>Laravel part of a site manifest: how the app is served and which long-running processes it has.</summary>
public sealed partial class LaravelOptions
{
    /// <summary>APP_ENV.</summary>
    public string AppEnvironment { get; set; } = "production";

    public LaravelServer Server { get; set; } = LaravelServer.Classic;

    /// <summary>Octane workers; 0 lets FrankenPHP decide (2 per CPU).</summary>
    public int OctaneWorkers { get; set; }

    /// <summary>Requests an Octane worker serves before it is recycled.</summary>
    public int OctaneMaxRequests { get; set; } = 500;

    /// <summary>Run <c>artisan migrate --force</c> at every deploy, before the new release goes live.</summary>
    public bool RunMigrations { get; set; } = true;

    /// <summary>Install the require-dev packages too: seeders that use factories need Faker.</summary>
    public bool DevPackages { get; set; }

    /// <summary>Task scheduler (<c>schedule:work</c>).</summary>
    public bool Scheduler { get; set; } = true;

    public List<QueueWorker> QueueWorkers { get; set; } = [];

    /// <summary>Laravel Horizon: supervises the Redis queues by itself, from config/horizon.php.</summary>
    public bool Horizon { get; set; }

    /// <summary>Laravel Reverb: WebSocket server.</summary>
    public bool Reverb { get; set; }
    public int ReverbPort { get; set; }

    /// <summary>Inertia server-side rendering (Node process).</summary>
    public bool InertiaSsr { get; set; }

    /// <summary>Laravel Pulse server metrics (<c>pulse:check</c>).</summary>
    public bool Pulse { get; set; }

    /// <summary>Pulse entries go through Redis and are stored by <c>pulse:work</c>.</summary>
    public bool PulseRedisIngest { get; set; }

    /// <summary>Laravel Nightwatch agent.</summary>
    public bool Nightwatch { get; set; }
    public int NightwatchPort { get; set; }

    /// <summary>Any other long-running artisan command of the app.</summary>
    public List<ArtisanProcess> CustomProcesses { get; set; } = [];

    /// <summary>laravel/framework version of the last build (informational).</summary>
    public string? FrameworkVersion { get; set; }

    /// <summary>Name of a queue worker or custom process: ends up in a unit name.</summary>
    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,29}\z")]
    public static partial Regex ProcessNameRegex();

    /// <summary>One or more queue names, comma separated, in priority order.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9._:-]{1,100}(,[A-Za-z0-9._:-]{1,100}){0,19}\z")]
    public static partial Regex QueueNamesRegex();

    /// <summary>Queue connection of config/queue.php.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_-]{0,49}\z")]
    public static partial Regex ConnectionRegex();

    /// <summary>
    /// Artisan command line for a systemd unit: command name, then plain arguments. No quotes, '$' or
    /// '%', which systemd would interpret.
    /// </summary>
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9:_-]*( [A-Za-z0-9:_./=,@+*-]+){0,30}\z")]
    public static partial Regex ArtisanCommandRegex();

    /// <summary>PHP class name, with or without its namespace.</summary>
    [GeneratedRegex(@"^\\?[A-Za-z_][A-Za-z0-9_]*(\\[A-Za-z_][A-Za-z0-9_]*)*\z")]
    public static partial Regex ClassNameRegex();
}

/// <summary>A group of identical <c>queue:work</c> processes.</summary>
public sealed class QueueWorker
{
    public string Name { get; set; } = "default";

    /// <summary>Queue connection; null uses the application's default one.</summary>
    public string? Connection { get; set; }

    /// <summary>Queues to work, in priority order (e.g. <c>high,default</c>).</summary>
    public string Queues { get; set; } = "default";
    public int Processes { get; set; } = 1;
    public int Tries { get; set; } = 3;

    /// <summary>Seconds a job may run. Must stay below <c>retry_after</c> in config/queue.php (90 by default).</summary>
    public int Timeout { get; set; } = 60;
    public int MemoryMb { get; set; } = 128;
}

/// <summary>A long-running artisan command, e.g. <c>mqtt:listen --topic=orders</c>.</summary>
public sealed class ArtisanProcess
{
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    public int Processes { get; set; } = 1;
}
