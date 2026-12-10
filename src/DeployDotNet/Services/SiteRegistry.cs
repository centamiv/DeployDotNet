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

    /// <summary>First free loopback port starting at 5000, not used by other sites nor already listening.</summary>
    public async Task<int> AllocatePortAsync(CancellationToken ct = default)
    {
        var used = (await ListAsync(ct)).Select(s => s.InternalPort).ToHashSet();
        var listening = await host.RunAsync("ss -Hltn | awk '{print $4}' | sed 's/.*://'", stream: false, ct: ct);
        foreach (var line in listening.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(line.Trim(), out var p)) used.Add(p);
        }
        var port = 5000;
        while (used.Contains(port)) port++;
        return port;
    }
}
