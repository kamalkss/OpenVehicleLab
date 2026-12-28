using System.Windows;

namespace OpenVehicleLab.Desktop.Themes;

/// <summary>
/// Swaps the colour token dictionary of one resource scope and remembers the choice in <see cref="UiPreferences"/>.
/// </summary>
internal sealed class ThemeService
{
    private const string TokenSuffix = "Tokens.xaml";
    private readonly ResourceDictionary _resources;
    private readonly UiPreferences _preferences;

    public ThemeService(ResourceDictionary resources, string preferencesPath)
        : this(resources, new UiPreferences(preferencesPath))
    {
    }

    private ThemeService(ResourceDictionary resources, UiPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(resources);
        _resources = resources;
        _preferences = preferences;
    }

    public static ThemeService ForApplication() => new(Application.Current.Resources, UiPreferences.ForThisUser());

    /// <summary>The theme whose tokens are active in this scope.</summary>
    public ThemeMode Current => ActiveIn(_resources);

    public static ThemeMode ActiveIn(ResourceDictionary resources) =>
        resources.MergedDictionaries.LastOrDefault(IsTokens)?.Source.OriginalString
            .EndsWith("Dark" + TokenSuffix, StringComparison.OrdinalIgnoreCase) == true
            ? ThemeMode.Dark
            : ThemeMode.Light;

    public void Apply(ThemeMode mode)
    {
        var tokens = new ResourceDictionary
        {
            Source = new Uri($"/OpenVehicleLab.Desktop;component/Themes/{mode}{TokenSuffix}", UriKind.Relative),
        };
        ResourceDictionary? active = _resources.MergedDictionaries.LastOrDefault(IsTokens);
        if (active is null)
        {
            _resources.MergedDictionaries.Add(tokens);
        }
        else
        {
            _resources.MergedDictionaries[_resources.MergedDictionaries.IndexOf(active)] = tokens;
        }
    }

    public ThemeMode LoadPreference() => _preferences.Theme;

    /// <summary>Returns false when the choice could not be written. The running theme is not affected.</summary>
    public bool TrySavePreference(ThemeMode mode) => _preferences.TrySave(mode);

    private static bool IsTokens(ResourceDictionary dictionary) =>
        dictionary.Source?.OriginalString.EndsWith(TokenSuffix, StringComparison.OrdinalIgnoreCase) == true;
}
