using System.Text.Json;
using DeployDotNet.Infrastructure;
using DeployDotNet.Models;

namespace DeployDotNet.Services;

/// <summary>Site manifests stored on the server in /etc/deploydotnet/sites.</summary>
public sealed class SiteRegistry(RemoteHost host)
{
    public async Task<IReadOnlyList<SiteDefinition>> ListAsync(CancellationToken ct = default)
    {
        var dir = Shell.Quote(RemotePaths.SitesDir);
        var result = await host.RunAsync($"[ -d {dir} ] && ls -1 {dir} | grep '\\.json$' || true", stream: false, ct: ct);
        var sites = new List<SiteDefinition>();
        foreach (var file in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var site = await GetAsync(Path.GetFileNameWithoutExtension(file), ct);
            if (site is not null) sites.Add(site);
        }
        return sites.OrderBy(s => s.Name).ToList();
    }

    public async Task<SiteDefinition?> GetAsync(string name, CancellationToken ct = default)
    {
        var json = await host.ReadFileAsync($"{RemotePaths.SitesDir}/{name}.json", ct: ct);
        return json is null ? null : JsonSerializer.Deserialize<SiteDefinition>(json, Json.Options);
    }

    public Task SaveAsync(SiteDefinition site, CancellationToken ct = default) =>
        host.WriteFileAsync(site.ManifestPath, JsonSerializer.Serialize(site, Json.Options), "0644", "root:root", ct);

    /// <summary>
    /// Gives the site the loopback ports it needs: the first free ones from 5000 up, not used by other sites
    /// nor already listening.
    /// </summary>
    /// <param name="keepExisting">Assign only the ports still missing (a feature turned on later).</param>
    public async Task AssignPortsAsync(SiteDefinition site, bool keepExisting = false, CancellationToken ct = default)
    {
        var used = (await ListAsync(ct)).Where(s => s.Name != site.Name).SelectMany(s => s.UsedPorts).ToHashSet();
        if (keepExisting) used.UnionWith(site.UsedPorts);
        var listening = await host.RunAsync("ss -Hltn | awk '{print $4}' | sed 's/.*://'", stream: false, ct: ct);
        foreach (var line in listening.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(line.Trim(), out var p)) used.Add(p);
        }

        site.InternalPort = Assign(site.InternalPort);
        if (site.Laravel is { } laravel)
        {
            laravel.ReverbPort = laravel.Reverb ? Assign(laravel.ReverbPort) : 0;
            laravel.NightwatchPort = laravel.Nightwatch ? Assign(laravel.NightwatchPort) : 0;
        }

        int Assign(int current)
        {
            if (keepExisting && current > 0) return current;
            var port = 5000;
            while (!used.Add(port)) port++;
            return port;
        }
    }
}
