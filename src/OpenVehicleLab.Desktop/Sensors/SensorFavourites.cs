using System.IO;
using System.Text.Json;

namespace OpenVehicleLab.Desktop.Sensors;

/// <summary>
/// The sensors a person marked, for each car. The file holds the built-in names of cars and sensors, and no values. A
/// damaged file means that nothing is marked. Without a path the choice lasts until the app closes.
/// </summary>
internal sealed class SensorFavourites(string? path)
{
    private const int MaxBytes = 256 * 1024;
    private const string NoCar = "other";
    private Dictionary<string, HashSet<string>>? _marked;

    public static SensorFavourites ForThisUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenVehicleLab", "sensor-favourites.json"));

    private Dictionary<string, HashSet<string>> Marked => _marked ??= Load();

    public bool Contains(string? car, string signalId) => Marked.TryGetValue(car ?? NoCar, out HashSet<string>? signals) && signals.Contains(signalId);

    /// <summary>Returns false when the choice could not be saved for next time.</summary>
    public bool TrySet(string? car, string signalId, bool favourite)
    {
        string key = car ?? NoCar;
        if (!Marked.TryGetValue(key, out HashSet<string>? signals))
        {
            Marked[key] = signals = new HashSet<string>(StringComparer.Ordinal);
        }

        return !(favourite ? signals.Add(signalId) : signals.Remove(signalId)) || Save();
    }

    private Dictionary<string, HashSet<string>> Load()
    {
        var marked = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        try
        {
            if (path is not null && new FileInfo(path) is { Exists: true, Length: <= MaxBytes }
                && JsonSerializer.Deserialize<Dictionary<string, string?[]?>>(File.ReadAllText(path)) is { } saved)
            {
                foreach ((string car, string?[]? signals) in saved)
                {
                    marked[car] = new HashSet<string>((signals ?? []).OfType<string>(), StringComparer.Ordinal);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            marked.Clear(); // Only a convenience.
        }

        return marked;
    }

    private bool Save()
    {
        if (path is null)
        {
            return true;
        }

        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } folder)
            {
                Directory.CreateDirectory(folder);
            }

            File.WriteAllText(path, JsonSerializer.Serialize(Marked));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
