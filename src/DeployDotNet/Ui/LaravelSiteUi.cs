using DeployDotNet.Infrastructure;
using DeployDotNet.Models;
using DeployDotNet.Providers;
using DeployDotNet.Services;
using Spectre.Console;
using static DeployDotNet.Ui.UiHelpers;

namespace DeployDotNet.Ui;

public sealed class LaravelSiteUi : ISiteUi
{
    private const string NightwatchToken = "NIGHTWATCH_TOKEN";

    public SiteKind Kind => SiteKind.Laravel;
    public string DefaultHealthPath => "/up";
    public string RedisHint => "for cache, queues, Horizon";
    public string WithoutDatabase(SiteDefinition site) => $"SQLite ({LaravelEnvironment.SqlitePath(site)})";
    public string PersistentFoldersHelp =>
        "The storage folder is always kept. Add here any other folder the app writes to (e.g. public/uploads), relative to the app.";

    public string? UploadParent(SiteDefinition site) => "storage/app/private";

    // -------------------------------------------------------------- new site

    public void AskProject(SiteDefinition site)
    {
        site.Laravel = new LaravelOptions();
        site.ProjectPath = AskFolder(".");
        site.Laravel.AppEnvironment = AskAppEnvironment(site.Laravel);
    }

    private static string AskFolder(string current) =>
        Ask("Folder of the Laravel app in the repo (the one with [italic]artisan[/]; . for the root):", current,
                v => LaravelProvider.IsValidAppPath(NormalizeFolder(v)), "Relative folder (e.g. backend), or . for the root")
            .Pipe(NormalizeFolder);

    private static string NormalizeFolder(string v)
    {
        v = v.Trim().TrimEnd('/');
        if (v.StartsWith("./", StringComparison.Ordinal)) v = v[2..];
        return v.Length == 0 ? "." : v;
    }

    private static string AskAppEnvironment(LaravelOptions o) =>
        Ask("APP_ENV:", o.AppEnvironment, Shell.WordRegex().IsMatch, "Letters, digits, '.', '_' and '-'");

    public async Task AskFeaturesAsync(SiteDefinition site, IDictionary<string, string> environment, ServiceManager services)
    {
        var o = LaravelEnvironment.Options(site);
        environment["APP_NAME"] = Ask("Application name (APP_NAME):", site.Name);
        o.Server = AskServer();
        o.RunMigrations = AnsiConsole.Confirm("Run the database migrations at every deploy?" +
            (site.SharesWith is null ? "" : $" (normally {Markup.Escape(site.SharesWith)} does)"), site.SharesWith is null);
        o.Scheduler = AnsiConsole.Confirm("Run the task scheduler (schedule:work)?", site.SharesWith is null);

        if (site.UseRedis) o.Horizon = AnsiConsole.Confirm("Run the queues with Laravel Horizon? (needs the laravel/horizon package)", false);
        if (o.Horizon)
        {
            await OfferQueueSafeRedisAsync(services);
        }
        else
        {
            var processes = AskNumber("Queue worker processes (queue:work; 0 for none):", site.SharesWith is null ? 1 : 0, 0, 64);
            if (processes > 0) o.QueueWorkers.Add(new QueueWorker { Processes = processes });
        }

        const string reverb = "Reverb: WebSockets (laravel/reverb)", ssr = "Inertia server-side rendering",
            pulse = "Pulse: server metrics (laravel/pulse)", nightwatch = "Nightwatch agent (laravel/nightwatch)";
        var extras = AnsiConsole.Prompt(new MultiSelectionPrompt<string>()
            .Title("Does the app use any of these? ([grey]space to select, enter to confirm; the packages must already be in composer.json[/])")
            .NotRequired()
            .AddChoices(reverb, ssr, pulse, nightwatch));
        o.Reverb = extras.Contains(reverb);
        o.InertiaSsr = extras.Contains(ssr);
        o.Pulse = extras.Contains(pulse);
        o.Nightwatch = extras.Contains(nightwatch);
        if (o.Pulse) AskPulseIngest(site, o);
        if (o.Nightwatch) environment[NightwatchToken] = AskSecret("Nightwatch token of this environment (NIGHTWATCH_TOKEN):");

        AnsiConsole.MarkupLine("[grey]All of this can be changed later from Manage site → Processes, where you can also add any other long-running artisan command.[/]");
    }

    private static LaravelServer AskServer() =>
        Choose("How should FrankenPHP run the app?", Enum.GetValues<LaravelServer>(), ServerLabel);

    private static string ServerLabel(LaravelServer s) => s == LaravelServer.Classic
        ? "Classic: a clean start at every request, works with any app"
        : "Octane: the app stays in memory, faster (needs the laravel/octane package)";

    private static void AskPulseIngest(SiteDefinition site, LaravelOptions o) =>
        o.PulseRedisIngest = site.UseRedis && AnsiConsole.Confirm("Send the Pulse entries through Redis? (adds the pulse:work process)", false);

    /// <summary>With an "allkeys" policy a full Redis may evict queued jobs.</summary>
    private static async Task OfferQueueSafeRedisAsync(ServiceManager services)
    {
        if (!await services.RedisMayEvictJobsAsync()) return;
        AnsiConsole.MarkupLine("[yellow]Redis on this server is set up as a cache: when its memory is full it may evict any key, queued jobs included.[/]");
        if (AnsiConsole.Confirm("Change it to evict only keys with an expiry (volatile-lru)? Redis restarts for a moment, for every site using it.", true))
            await UiHelpers.RunAsync("Updating Redis", () => services.ProtectRedisQueuesAsync());
    }

    // --------------------------------------------------------------- summary

    public IEnumerable<(string Label, string Value)> Summary(SiteDefinition s)
    {
        var o = LaravelEnvironment.Options(s);
        yield return ("App folder", s.ProjectPath == "." ? "root of the repository" : s.ProjectPath);
        yield return ("Laravel", $"FrankenPHP, {(o.Server == LaravelServer.Octane ? "Octane" : "classic mode")}   Environment: {o.AppEnvironment}");
        yield return ("Migrations", o.RunMigrations ? "at every deploy" : "manual");
        yield return ("Processes", ProcessList(o));
    }

    private static string ProcessList(LaravelOptions o)
    {
        var list = new List<string>();
        if (o.Scheduler) list.Add("scheduler");
        if (o.Horizon) list.Add("Horizon");
        list.AddRange(o.QueueWorkers.Select(q => $"queue {q.Name} ×{q.Processes}"));
        if (o.Reverb) list.Add("Reverb");
        if (o.InertiaSsr) list.Add("Inertia SSR");
        if (o.Pulse) list.Add("Pulse");
        if (o.Nightwatch) list.Add("Nightwatch");
        list.AddRange(o.CustomProcesses.Select(p => p.Processes == 1 ? p.Name : $"{p.Name} ×{p.Processes}"));
        return list.Count == 0 ? "none" : string.Join(", ", list);
    }

    // -------------------------------------------------------------- settings

    public IReadOnlyList<SiteAction> Settings(SiteDefinition site)
    {
        var o = LaravelEnvironment.Options(site);
        var settings = new List<SiteAction>
        {
            new("Application folder", async ctx =>
            {
                site.ProjectPath = await ChooseFolderAsync(ctx.Manager, site);
                return ChangeEffect.Deploy;
            }, site.ProjectPath),
            new("APP_ENV", _ =>
            {
                o.AppEnvironment = AskAppEnvironment(o);
                return Task.FromResult(ChangeEffect.Restart);
            }, o.AppEnvironment),
            new("Server mode", async ctx =>
            {
                var picked = AskServer();
                if (picked == o.Server) return ChangeEffect.None;
                o.Server = picked;
                return await EffectAsync(ctx, site, picked == LaravelServer.Octane ? ["laravel/octane"] : [], build: false);
            }, o.Server.ToString()),
            new("Database migrations at every deploy", _ =>
            {
                o.RunMigrations = AnsiConsole.Confirm("Run the database migrations at every deploy?", o.RunMigrations);
                return Task.FromResult(ChangeEffect.Save);
            }, YesNo(o.RunMigrations)),
            new("Composer dev packages (Faker, for seeders)", _ =>
            {
                AnsiConsole.MarkupLine("[grey]Seeders that use factories need Faker, normally a dev package. Leave them out in production.[/]");
                var picked = AnsiConsole.Confirm("Install the dev packages (require-dev) too?", o.DevPackages);
                if (picked == o.DevPackages) return Task.FromResult(ChangeEffect.None);
                o.DevPackages = picked;
                return Task.FromResult(ChangeEffect.Deploy);
            }, YesNo(o.DevPackages)),
        };
        if (o.Server == LaravelServer.Octane)
        {
            settings.Add(new("Octane workers", _ =>
            {
                o.OctaneWorkers = AskNumber("Octane workers (0 = automatic, 2 per CPU):", o.OctaneWorkers, 0, 512);
                return Task.FromResult(ChangeEffect.Restart);
            }, o.OctaneWorkers == 0 ? "automatic" : o.OctaneWorkers.ToString()));
            settings.Add(new("Requests before an Octane worker is recycled", _ =>
            {
                o.OctaneMaxRequests = AskNumber("Requests before a worker is recycled:", o.OctaneMaxRequests, 1, 1_000_000);
                return Task.FromResult(ChangeEffect.Restart);
            }, o.OctaneMaxRequests.ToString()));
        }
        return settings;
    }

    private static async Task<string> ChooseFolderAsync(SiteManager manager, SiteDefinition site)
    {
        const string manual = "Enter it manually...";
        var folders = (await manager.ListRepositoryFilesAsync(site, ["artisan", "*/artisan"]))
            .Select(f => f.Contains('/') ? f[..f.LastIndexOf('/')] : ".").ToList();
        if (folders.Count > 0)
        {
            var picked = Choose("Folder of the Laravel app (from the repository)", folders.Append(manual));
            if (picked != manual) return picked;
        }
        return AskFolder(site.ProjectPath);
    }

    /// <summary>
    /// A restart is enough if the active release already has the packages the change needs and nothing
    /// has to be compiled; otherwise only a deploy can bring them.
    /// </summary>
    private static async Task<ChangeEffect> EffectAsync(SiteUiContext ctx, SiteDefinition site, IReadOnlyCollection<string> packages, bool build)
    {
        if (packages.Count > 0)
        {
            var installed = await ctx.Manager.InstalledPackagesAsync(site);
            var missing = packages.Where(p => !installed.Contains(p)).ToList();
            if (missing.Count > 0)
            {
                AnsiConsole.MarkupLine($"[yellow]Not in the active release: {string.Join(", ", missing)}. Add the package to the project " +
                                       "(composer require), run its install command, commit and push before deploying.[/]");
                return ChangeEffect.DeployNow;
            }
        }
        return build ? ChangeEffect.DeployNow : ChangeEffect.Restart;
    }

    // --------------------------------------------------------------- actions

    public IReadOnlyList<SiteAction> Actions(SiteDefinition site) =>
    [
        new("Processes (queues, scheduler, WebSockets, workers)", ctx => ProcessesAsync(ctx, site), ProcessList(LaravelEnvironment.Options(site))),
        new("Seed the database", ctx => SeedAsync(ctx, site)),
        new("Run an artisan command", ctx => ArtisanAsync(ctx, site)),
    ];

    private async Task<ChangeEffect> ProcessesAsync(SiteUiContext ctx, SiteDefinition site)
    {
        const string scheduler = "Scheduler", horizon = "Horizon", reverb = "Reverb (WebSockets)", ssr = "Inertia SSR", pulse = "Pulse",
            nightwatch = "Nightwatch agent", addQueue = "+ Add a queue worker", addCustom = "+ Add another artisan process",
            apply = "Apply the changes";
        var o = LaravelEnvironment.Options(site);
        var before = Snapshot(site);
        var packagesBefore = LaravelProvider.RequiredPackages(o).ToHashSet();
        var build = false;

        while (true)
        {
            Header($"Processes — {site.Name}");
            var entries = new List<(string Label, Func<Task> Run)>
            {
                (Label(scheduler, o.Scheduler), () => { o.Scheduler = !o.Scheduler; return Task.CompletedTask; }),
                (Label(horizon, o.Horizon), () => ToggleHorizonAsync(ctx, site, o)),
                (Label(reverb, o.Reverb), () => { o.Reverb = !o.Reverb; build |= o.Reverb; return Task.CompletedTask; }),
                (Label(ssr, o.InertiaSsr), () => { o.InertiaSsr = !o.InertiaSsr; build |= o.InertiaSsr; return Task.CompletedTask; }),
                (Label(pulse, o.Pulse), () =>
                {
                    o.Pulse = !o.Pulse;
                    o.PulseRedisIngest = false;
                    if (o.Pulse) AskPulseIngest(site, o);
                    return Task.CompletedTask;
                }),
                (Label(nightwatch, o.Nightwatch), () => ToggleNightwatchAsync(ctx, site, o)),
            };
            foreach (var q in o.QueueWorkers)
            {
                entries.Add(($"Queue worker {q.Name}: {q.Processes} × queue:work {q.Connection} [{q.Queues}], timeout {q.Timeout}s, tries {q.Tries}, {q.MemoryMb} MB", () =>
                {
                    if (EditOrRemove(q.Name) is not { } edit) return Task.CompletedTask;
                    if (edit) EditQueueWorker(q); else o.QueueWorkers.Remove(q);
                    return Task.CompletedTask;
                }));
            }
            foreach (var p in o.CustomProcesses)
            {
                entries.Add(($"Process {p.Name}: {p.Processes} × artisan {p.Command}", () =>
                {
                    if (EditOrRemove(p.Name) is not { } edit) return Task.CompletedTask;
                    if (edit) EditCustomProcess(p); else o.CustomProcesses.Remove(p);
                    return Task.CompletedTask;
                }));
            }
            entries.Add((addQueue, () =>
            {
                var q = new QueueWorker { Name = AskProcessName("Worker name:", o.QueueWorkers.Select(w => w.Name), o.QueueWorkers.Count == 0 ? "default" : null) };
                EditQueueWorker(q);
                o.QueueWorkers.Add(q);
                return Task.CompletedTask;
            }));
            entries.Add((addCustom, () =>
            {
                var p = new ArtisanProcess { Name = AskProcessName("Process name:", o.CustomProcesses.Select(c => c.Name)) };
                EditCustomProcess(p);
                o.CustomProcesses.Add(p);
                return Task.CompletedTask;
            }));

            var changed = Snapshot(site) != before;
            var labels = entries.Select(e => e.Label).ToList();
            if (changed) labels.Add(apply);
            labels.Add(Back);

            var index = Choose("Select a process to change it", Enumerable.Range(0, labels.Count), i => labels[i]);
            if (index < entries.Count) { await entries[index].Run(); continue; }
            if (labels[index] == Back)
            {
                if (!changed || AnsiConsole.Confirm("Discard the changes?", false)) return ChangeEffect.None;
                continue;
            }

            var added = LaravelProvider.RequiredPackages(o).Where(p => !packagesBefore.Contains(p)).ToList();
            // Switched on and off again: nothing to compile.
            return await EffectAsync(ctx, site, added, build && added.Any(p => p is "laravel/reverb" or "inertiajs/inertia-laravel"));
        }

        static string Label(string name, bool on) => $"{name}: {(on ? "on" : "off")}";
    }

    private static string Snapshot(SiteDefinition site) => System.Text.Json.JsonSerializer.Serialize(site.Laravel);

    private static bool? EditOrRemove(string name)
    {
        const string edit = "Change", remove = "Remove";
        return Choose(name, [edit, remove, Back]) switch { edit => true, remove => false, _ => null };
    }

    private static async Task ToggleHorizonAsync(SiteUiContext ctx, SiteDefinition site, LaravelOptions o)
    {
        if (o.Horizon) { o.Horizon = false; return; }
        if (!site.UseRedis)
        {
            AnsiConsole.MarkupLine("[yellow]Horizon works only with Redis, and this site was not connected to the server's one when it was created.[/]");
            if (!AnsiConsole.Confirm("Did you set REDIS_HOST, REDIS_PORT and REDIS_PASSWORD in the site's variables?", false)) return;
        }
        else await OfferQueueSafeRedisAsync(ctx.Services);

        o.Horizon = true;
        if (o.QueueWorkers.Count > 0 &&
            AnsiConsole.Confirm("Horizon starts its own workers (config/horizon.php). Remove the queue workers configured here?", true))
            o.QueueWorkers.Clear();
    }

    private static async Task ToggleNightwatchAsync(SiteUiContext ctx, SiteDefinition site, LaravelOptions o)
    {
        if (o.Nightwatch) { o.Nightwatch = false; return; }
        var env = await ctx.Manager.ReadEnvAsync(site);
        if (!env.ContainsKey(NightwatchToken))
        {
            env[NightwatchToken] = AskSecret("Nightwatch token of this environment (NIGHTWATCH_TOKEN):");
            await ctx.Manager.WriteEnvAsync(site, env);
        }
        o.Nightwatch = true;
    }

    private static string AskProcessName(string question, IEnumerable<string> used, string? suggestion = null)
    {
        var names = used.ToHashSet();
        return Ask(question, suggestion, v => LaravelOptions.ProcessNameRegex().IsMatch(v) && !names.Contains(v),
            "Up to 30 lowercase letters, digits, '-', starting with a letter (not already used)");
    }

    private static void EditQueueWorker(QueueWorker q)
    {
        const string appDefault = "default";
        q.Queues = Ask("Queues, in priority order (comma separated, e.g. high,default):", q.Queues,
            LaravelOptions.QueueNamesRegex().IsMatch, "Queue names separated by commas, without spaces");
        var connection = Ask("Queue connection (- for the app's default one):", q.Connection ?? "-",
            v => v == "-" || LaravelOptions.ConnectionRegex().IsMatch(v), $"Name of a connection in config/queue.php, or - for the {appDefault}");
        q.Connection = connection == "-" ? null : connection;
        q.Processes = AskNumber("Processes:", q.Processes, 1, 64);
        q.Tries = AskNumber("Attempts before a job fails (0 = no limit):", q.Tries, 0, 1000);
        q.Timeout = AskNumber("Seconds a job may run:", q.Timeout, 1, 86_400);
        if (q.Timeout >= 90)
            AnsiConsole.MarkupLine("[yellow]retry_after in config/queue.php (90 seconds by default) must be higher than this, or long jobs run twice.[/]");
        q.MemoryMb = AskNumber("Memory limit of a worker (MB):", q.MemoryMb, 32, 65_536);
    }

    private static void EditCustomProcess(ArtisanProcess p)
    {
        p.Command = Ask("Artisan command that keeps running (without 'php artisan', e.g. mqtt:listen --topic=orders):",
            p.Command.Length == 0 ? null : p.Command,
            LaravelOptions.ArtisanCommandRegex().IsMatch, "A command name and plain arguments, separated by single spaces (no quotes, $ or %)");
        p.Processes = AskNumber("Processes:", p.Processes, 1, 64);
    }

    private static async Task<ChangeEffect> SeedAsync(SiteUiContext ctx, SiteDefinition site)
    {
        const string all = "Run the seeders (db:seed)", one = "Run one seeder...",
            fresh = "Start over: delete all the data, migrate and seed (migrate:fresh --seed)";
        var o = LaravelEnvironment.Options(site);
        var picked = Choose("Seed the database", [all, one, fresh, Back]);
        if (picked == Back) return ChangeEffect.None;

        string[] command = ["db:seed", "--force"];
        if (picked == one)
        {
            command = [.. command, "--class=" + Ask("Seeder class (e.g. DemoSeeder, or with its namespace):",
                validate: LaravelOptions.ClassNameRegex().IsMatch, error: "A PHP class name")];
        }
        else if (picked == fresh) command = ["migrate:fresh", "--seed", "--force"];

        if (!(await ctx.Manager.InstalledPackagesAsync(site)).Contains("fakerphp/faker"))
        {
            AnsiConsole.MarkupLine("[yellow]Faker is not installed: seeders that use factories will fail. If yours do, turn on " +
                                   "'Composer dev packages' in Settings and deploy first.[/]");
        }

        if (picked == fresh)
        {
            AnsiConsole.MarkupLine($"[red]This deletes every table of the database of {Markup.Escape(site.Name)} (APP_ENV: {Markup.Escape(o.AppEnvironment)}). It cannot be undone.[/]");
            if (Ask($"To confirm, type the site name ([bold]{site.Name}[/]):") != site.Name)
            {
                AnsiConsole.MarkupLine("[yellow]Cancelled.[/]");
                return ChangeEffect.None;
            }
        }
        else if (!AnsiConsole.Confirm($"Seed the database of {Markup.Escape(site.Name)} (APP_ENV: {Markup.Escape(o.AppEnvironment)})? Seeding twice may duplicate the data.",
                     o.AppEnvironment != "production"))
        {
            return ChangeEffect.None;
        }

        await UiHelpers.RunAsync("artisan " + string.Join(' ', command), () => ctx.Manager.RunArtisanAsync(site, command));
        return ChangeEffect.None;
    }

    private static async Task<ChangeEffect> ArtisanAsync(SiteUiContext ctx, SiteDefinition site)
    {
        const string other = "Another command...";
        var command = Choose("Artisan command", [
            other, "about", "migrate:status", "migrate --force", "queue:failed", "queue:retry all", "schedule:list", "cache:clear", "down", "up", Back]);
        if (command == Back) return ChangeEffect.None;
        if (command == other)
        {
            command = Ask("Command (without 'php artisan'; it cannot ask questions):",
                validate: v => Shell.SplitArguments(v) is { Count: > 0 }, error: "Empty command or unbalanced quotes");
        }
        await UiHelpers.RunAsync($"artisan {command}", () => ctx.Manager.RunArtisanAsync(site, Shell.SplitArguments(command)!));
        return ChangeEffect.None;
    }

    // ----------------------------------------------------------- environment

    public string EnvHelp => "The variables of your .env file. Those marked 'automatic' are set by DeployDotNet: add one with the same name to replace it.";
    public string ToEnvKey(string key) => key.Trim();
    public string? ToAppKey(string envKey) => null;
    public IReadOnlyDictionary<string, string> DefaultVariables(SiteDefinition site) => LaravelEnvironment.Defaults(site);

    // Same variables as LaravelEnvironment.BuildVariables
    public bool NeedsDeploy(string envKey) =>
        envKey.StartsWith("VITE_", StringComparison.Ordinal) || envKey is "APP_NAME" or "APP_URL" or "APP_ENV" or "REVERB_APP_KEY";

    private static string YesNo(bool v) => v ? "yes" : "no";
}
