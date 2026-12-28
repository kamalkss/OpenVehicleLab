using System.IO;
using System.Windows;
using OpenVehicleLab.Desktop.AskAi;

namespace OpenVehicleLab.Desktop;

/// <summary>The "Ask AI" page, opened from the Start page.</summary>
public partial class MainWindow
{
    private AskAiWindow? _askAi;

    internal string AppFolder { get; set; } = AppContext.BaseDirectory;

    internal Action<string> CopyForAi { get; set; } = Clipboard.SetText;

    private void ShowAskAi()
    {
        if (_askAi is null)
        {
            string workspace = _carFolder
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OpenVehicleLab-car-workspace");
            _askAi = new AskAiWindow(AskAiWindow.FindServer(AppFolder), workspace, CopyForAi) { Owner = this, FontSize = FontSize };
            _askAi.Resources.MergedDictionaries.Add(Resources);
            _askAi.Closed += (_, _) => _askAi = null;
            _askAi.Show();
        }

        _askAi.Activate();
    }
}
