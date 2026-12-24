using System.Security.Cryptography;
using DeployDotNet.Infrastructure;
using DeployDotNet.Models;

namespace DeployDotNet.Providers;

/// <summary>
/// Environment of a Laravel site. Laravel never overrides variables that already exist in the process
/// environment, so no .env file is needed on the server: secrets come from the site's root-only env
/// file, the rest from <see cref="Defaults"/>, which that file overrides.
/// </summary>
public static class LaravelEnvironment
{
    /// <summary>Variables derived from the manifest. No secrets in here: the file is not one.</summary>
    public static SortedDictionary<string, string> Defaults(SiteDefinition site)
    {
        var o = Options(site);
        var tls = site.EnableHttps && site.HttpsCertificateIssued;
        var env = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["APP_ENV"] = o.AppEnvironment,
            ["APP_DEBUG"] = "false",
            ["APP_URL"] = $"{(tls ? "https" : "http")}://{site.PrimaryDomain}",
            // The console of every process ends up in journald.
            ["LOG_CHANNEL"] = "stderr",
            ["LOG_LEVEL"] = "info",
            // Laravel derives its prefixes from APP_NAME: two apps with the same name would share keys.
            ["CACHE_PREFIX"] = $"{site.Name}-cache-",
            ["DEPLOY_SHARED_PATH"] = site.SharedPath,
        };
        if (tls) env["SESSION_SECURE_COOKIE"] = "true";

        if (site.Database == DatabaseKind.None)
        {
            env["DB_CONNECTION"] = "sqlite";
            env["DB_DATABASE"] = SqlitePath(site);
        }
        if (site.UseRedis)
        {
            env["CACHE_STORE"] = "redis";
            env["REDIS_PREFIX"] = RedisPrefix(site);
            env["HORIZON_PREFIX"] = HorizonPrefix(site);
        }
        if (o.Horizon) env["QUEUE_CONNECTION"] = "redis";
        // Its jobs may be classes the other app does not have, and nobody here would run them.
        else if (site.SharesWith is not null && o.QueueWorkers.Count == 0) env["QUEUE_CONNECTION"] = "sync";
        if (o.Pulse && o.PulseRedisIngest) env["PULSE_INGEST_DRIVER"] = "redis";
        if (o.Nightwatch) env["NIGHTWATCH_INGEST_URI"] = $"127.0.0.1:{o.NightwatchPort}";
        if (o.Server == LaravelServer.Octane) env["OCTANE_SERVER"] = "frankenphp";
        if (o.Reverb)
        {
            env["BROADCAST_CONNECTION"] = "reverb";
            env["REVERB_SERVER_HOST"] = "127.0.0.1";
            env["REVERB_SERVER_PORT"] = $"{o.ReverbPort}";
            // The public address, as in Laravel's documentation: some apps pass these to the browser too.
            env["REVERB_HOST"] = site.PrimaryDomain;
            env["REVERB_PORT"] = tls ? "443" : "80";
            env["REVERB_SCHEME"] = tls ? "https" : "http";
            // Browsers connect through nginx. Compiled into the assets, so based on the HTTPS that was
            // asked for: at the first build the certificate does not exist yet.
            env["VITE_REVERB_HOST"] = site.PrimaryDomain;
            env["VITE_REVERB_PORT"] = site.EnableHttps ? "443" : "80";
            env["VITE_REVERB_SCHEME"] = site.EnableHttps ? "https" : "http";
        }
        return env;
    }

    public static string RedisPrefix(SiteDefinition site) => $"{site.Name}-database-";

    public static string HorizonPrefix(SiteDefinition site) => $"{site.Name}_horizon:";

    public static string SqlitePath(SiteDefinition site) => $"{site.SharesWithPath ?? site.SharedPath}/database/database.sqlite";

    /// <summary>Adds APP_KEY and the Reverb credentials if missing; existing values are never replaced.</summary>
    public static bool EnsureSecrets(SiteDefinition site, IDictionary<string, string> env)
    {
        var changed = Add("APP_KEY", () => "base64:" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        if (Options(site).Reverb)
        {
            changed |= Add("REVERB_APP_ID", () => RandomNumberGenerator.GetInt32(100_000, 1_000_000).ToString());
            changed |= Add("REVERB_APP_KEY", () => Shell.GeneratePassword(20));
            changed |= Add("REVERB_APP_SECRET", () => Shell.GeneratePassword());
        }
        return changed;

        bool Add(string key, Func<string> value)
        {
            if (env.TryGetValue(key, out var current) && current.Length > 0) return false;
            env[key] = value();
            return true;
        }
    }

    /// <summary>
    /// What the asset build may see: the VITE_* variables, which end up in public JavaScript anyway, and
    /// the application's name and address. Secrets stay out of the build.
    /// </summary>
    public static SortedDictionary<string, string> BuildVariables(SiteDefinition site, IReadOnlyDictionary<string, string> environment)
    {
        var all = Defaults(site);
        foreach (var (k, v) in environment) all[k] = v;

        var build = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in all)
            if (k.StartsWith("VITE_", StringComparison.Ordinal) || k is "APP_ENV" or "APP_NAME" or "APP_URL") build[k] = v;
        if (all.TryGetValue("APP_NAME", out var name)) build.TryAdd("VITE_APP_NAME", name);
        if (Options(site).Reverb && all.TryGetValue("REVERB_APP_KEY", out var key)) build.TryAdd("VITE_REVERB_APP_KEY", key);
        return build;
    }

    public static LaravelOptions Options(SiteDefinition site) =>
        site.Laravel ?? throw new InvalidOperationException($"The manifest of {site.Name} has no Laravel settings.");
}
