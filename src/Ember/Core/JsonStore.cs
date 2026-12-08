using System.IO;
using System.Text.Json;

namespace Ember.Core;

/// <summary>Tiny JSON persistence in <see cref="Paths.Data"/>. Writes are atomic (temp file + move).</summary>
public static class JsonStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static T Load<T>(string fileName) where T : new()
    {
        var path = Path.Combine(Paths.Data, fileName);
        if (!File.Exists(path)) return new T();
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? new T();
        }
        catch (JsonException)
        {
            // Corrupt file: keep a copy for diagnosis rather than silently losing it, then start fresh.
            File.Copy(path, path + ".corrupt", overwrite: true);
            return new T();
        }
    }

    public static void Save<T>(string fileName, T value)
    {
        var path = Path.Combine(Paths.Data, fileName);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
        File.Move(tmp, path, overwrite: true);
    }
}
