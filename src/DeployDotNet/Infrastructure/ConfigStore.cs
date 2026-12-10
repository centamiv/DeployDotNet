using System.Text.Json;
using DeployDotNet.Models;

namespace DeployDotNet.Infrastructure;

/// <summary>Loads/saves the local config (~/.config/deploydotnet/config.json).</summary>
public sealed class ConfigStore
{
    private readonly string _path;

    public ConfigStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".config", "deploydotnet", "config.json");
    }

    public string FilePath => _path;

    public AppConfig Load()
    {
        if (!File.Exists(_path)) return new AppConfig();
        using var stream = File.OpenRead(_path);
        return JsonSerializer.Deserialize<AppConfig>(stream, Json.Options) ?? new AppConfig();
    }

    public void Save(AppConfig config)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(config, Json.Options));
        File.Move(tmp, _path, overwrite: true);
    }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };
}
