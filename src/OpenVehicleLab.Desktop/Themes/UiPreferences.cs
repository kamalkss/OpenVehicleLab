using System.IO;
using System.Text.Json;

namespace OpenVehicleLab.Desktop.Themes;

/// <summary>
/// The small file that remembers how a person likes the window. It holds the theme and the view, and nothing about a car.
/// A missing, damaged or unreadable choice means the first value of its list.
/// </summary>
internal sealed class UiPreferences
{
    private const int MaxBytes = 4096;
    private const string ThemeName = "theme";
    private const string ViewName = "view";
    private readonly string _path;

    public UiPreferences(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
    }

    public static UiPreferences ForThisUser() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenVehicleLab", "ui-preferences.json"));

    public ThemeMode Theme => Read<ThemeMode>(ThemeName) ?? ThemeMode.Light;

    public ViewMode View => Read<ViewMode>(ViewName) ?? ViewMode.Simple;

    /// <summary>Returns false when the choice could not be written.</summary>
    public bool TrySave(ThemeMode theme) => TryWrite(theme, Read<ViewMode>(ViewName));

    /// <inheritdoc cref="TrySave(ThemeMode)"/>
    public bool TrySave(ViewMode view) => TryWrite(Read<ThemeMode>(ThemeName), view);

    private T? Read<T>(string name)
        where T : struct, Enum
    {
        try
        {
            var file = new FileInfo(_path);
            if (!file.Exists || file.Length > MaxBytes)
            {
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(_path));
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(name, out JsonElement value)
                && value.ValueKind == JsonValueKind.String
                    ? Enum.GetValues<T>().Cast<T?>().FirstOrDefault(choice => value.ValueEquals(choice.ToString()))
                    : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private bool TryWrite(ThemeMode? theme, ViewMode? view)
    {
        var choices = new Dictionary<string, string>();
        if (theme is not null)
        {
            choices[ThemeName] = theme.Value.ToString();
        }

        if (view is not null)
        {
            choices[ViewName] = view.Value.ToString();
        }

        string temporary = _path + ".tmp";
        try
        {
            if (Path.GetDirectoryName(_path) is { Length: > 0 } directory)
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(temporary, JsonSerializer.Serialize(choices));
            File.Move(temporary, _path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DeleteIfPresent(temporary);
            return false;
        }
    }

    private static void DeleteIfPresent(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A left-over temporary file is harmless; the save already reported failure.
        }
    }
}
