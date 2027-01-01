using System.IO;
using System.Text.Json;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Car.Wizard;

/// <summary>
/// Remembers which car of the built-in list was chosen last. The file holds that list's own name for it and nothing
/// about the adapter. A missing or damaged file means the first car.
/// </summary>
internal sealed class LastCar(string path)
{
    private const int MaxBytes = 4096;

    public static LastCar ForThisUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenVehicleLab", "last-car.json"));

    public CarProfile Load()
    {
        try
        {
            var file = new FileInfo(path);
            if (file.Exists && file.Length <= MaxBytes)
            {
                string? id = JsonSerializer.Deserialize<Saved>(File.ReadAllText(path))?.Car;
                return CarProfile.Selectable.FirstOrDefault(c => c.Id == id) ?? CarProfile.All[0];
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Only a convenience. The person sees and can change the car.
        }

        return CarProfile.All[0];
    }

    public void Save(CarProfile car)
    {
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } folder)
            {
                Directory.CreateDirectory(folder);
            }

            File.WriteAllText(path, JsonSerializer.Serialize(new Saved(car.Id)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next visit starts with the first car.
        }
    }

    private sealed record Saved(string? Car);
}
