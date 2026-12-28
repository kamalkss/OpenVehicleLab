using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Controls;
using OpenVehicleLab.Desktop.Car.Wizard;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>
/// The Live car screen: the step-by-step wizard first, and the separate screens under "Manual connection". Only one of
/// them exists at a time, so they can never hold two connections.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class CarHomeView : UserControl, IDisposable
{
    private readonly Func<ConnectWizardView> _newWizard;
    private readonly Func<CarLiveView> _newManual;
    private readonly WrapPanel _bar = new() { Margin = new Thickness(14, 10, 14, 0) };
    private bool _onlySteps;
    private readonly ContentControl _host = new() { Focusable = false };
    private readonly TextBlock _note = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };

    public CarHomeView(Func<ConnectWizardView> newWizard, Func<CarLiveView> newManual)
    {
        _newWizard = newWizard;
        _newManual = newManual;
        _bar.Children.Add(SwitchButton);
        _bar.Children.Add(_note);
        var root = new DockPanel();
        DockPanel.SetDock(_bar, Dock.Top);
        root.Children.Add(_bar);
        root.Children.Add(_host);
        Content = root;
        SwitchButton.Click += (_, _) => Switch();
        Show(_newWizard());
    }

    internal Button SwitchButton { get; } = new() { Margin = new Thickness(0, 0, 8, 0) };

    internal string NoteText => _note.Text;

    internal ConnectWizardView? Wizard => _host.Content as ConnectWizardView;

    internal CarLiveView? Manual => _host.Content as CarLiveView;

    internal Task ShutdownAsync() => Wizard?.ShutdownAsync() ?? Manual?.ShutdownAsync() ?? Task.CompletedTask;

    public void Dispose()
    {
        (_host.Content as IDisposable)?.Dispose();
        _host.Content = null;
        GC.SuppressFinalize(this);
    }

    /// <summary>Hides the way to the manual screens. A person who is already there keeps the way back.</summary>
    internal void ShowOnlySteps(bool onlySteps)
    {
        _onlySteps = onlySteps;
        ShowSwitch();
    }

    private void ShowSwitch()
    {
        _bar.Visibility = _onlySteps && Wizard is not null ? Visibility.Collapsed : Visibility.Visible;
        Wizard?.UseCards(_onlySteps);
    }

    private void Switch()
    {
        if (Wizard?.IsBusy == true || Manual?.IsBusy == true)
        {
            _note.Text = "Stop and disconnect first.";
            return;
        }

        bool toManual = Wizard is not null;
        (_host.Content as IDisposable)?.Dispose();
        Show(toManual ? _newManual() : _newWizard());
    }

    private void Show(UserControl view)
    {
        _host.Content = view;
        SwitchButton.Content = view is ConnectWizardView ? "Manual connection" : "Back to step by step";
        _note.Text = view is ConnectWizardView ? "Also for the ESP32 boards, and to choose sensors yourself." : string.Empty;
        ShowSwitch();
    }
}
