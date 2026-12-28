using System.Windows;
using OpenVehicleLab.Desktop.Sensors;
using OpenVehicleLab.Desktop.Themes;

namespace OpenVehicleLab.Desktop;

/// <summary>WPF application entry point supporting interactive launch, --demo, or --session.</summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnStartup(e);

        string? initialWorkspace = null;
        string? initialSessionId = null;
        bool loadDemo = false;
        bool loadEnhancedDemo = false;

        string[] args = e.Args;
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--demo", StringComparison.OrdinalIgnoreCase))
            {
                loadDemo = true;
            }
            else if (string.Equals(args[i], "--enhanced-demo", StringComparison.OrdinalIgnoreCase))
            {
                loadEnhancedDemo = true;
            }
            else if (string.Equals(args[i], "--session", StringComparison.OrdinalIgnoreCase) && i + 2 < args.Length)
            {
                initialWorkspace = args[++i];
                initialSessionId = args[++i];
            }
        }

        ThemeService themes = ThemeService.ForApplication();
        themes.Apply(themes.LoadPreference());

        var window = new MainWindow(initialWorkspace, initialSessionId, loadDemo, loadEnhancedDemo);
        window.Favourites = SensorFavourites.ForThisUser();
        window.BeginAtStart(UiPreferences.ForThisUser(), AcquisitionMonitor.DefaultCarWorkspace);
        MainWindow = window;
        window.Show();
    }
}
