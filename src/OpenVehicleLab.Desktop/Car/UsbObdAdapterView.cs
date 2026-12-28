using System.ComponentModel;
using System.IO;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>Find a commercial USB OBD-II adapter and check that it answers. Nothing is asked of the car.</summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class UsbObdAdapterView : UserControl, IAdapterView
{
    private readonly UsbObdRoute _route;
    private readonly Button _detect = new() { Content = "Detect adapters", Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _check = new() { Content = "Check adapter", Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _read = new() { Content = "Read this car", IsEnabled = false };
    private readonly ListBox _devices = new() { Margin = new Thickness(0, 8, 0, 8), MaxHeight = 260 };
    private readonly TextBlock _result = new() { TextWrapping = TextWrapping.Wrap };

    public UsbObdAdapterView(UsbObdRoute route)
    {
        _route = route;
        _devices.DisplayMemberPath = nameof(UsbObdAdapterChoice.Description);
        AutomationProperties.SetName(_devices, "USB adapters found");

        var buttons = new WrapPanel();
        foreach (UIElement element in new UIElement[] { _detect, _check, _read })
        {
            buttons.Children.Add(element);
        }

        var root = new StackPanel { Margin = new Thickness(14, 4, 14, 14) };
        root.Children.Add(buttons);
        root.Children.Add(_devices);
        root.Children.Add(_result);
        Content = root;

        _detect.Click += (_, _) => Detect();
        _check.Click += async (_, _) => await CheckAsync();
        _read.Click += (_, _) =>
        {
            if (Selected is { CanConnect: true, PortName: { } port })
            {
                ReadRequested?.Invoke(port);
            }
        };
        _devices.SelectionChanged += (_, _) =>
        {
            Permission = FindPermission();
            ShowSelection();
        };
        Detect();
    }

    /// <summary>Raised with the COM port when the user wants to read the car through it.</summary>
    public event Action<string>? ReadRequested;

    public event Action? StateChanged;

    public event Action<OpenDenialReason>? Refused;

    public PermissionRequest? Permission { get; private set; }

    public bool IsBusy => !_detect.IsEnabled;

    public void SearchAgain() => Detect();

    internal bool HasReadListener => ReadRequested is not null;

    internal IReadOnlyList<UsbObdAdapterChoice> Found => _devices.ItemsSource as IReadOnlyList<UsbObdAdapterChoice> ?? [];

    internal int SelectedIndex { set => _devices.SelectedIndex = value; }

    internal bool CanUseSelection => _check.IsEnabled && _read.IsEnabled;

    internal string ResultText => _result.Text;

    private UsbObdAdapterChoice? Selected => _devices.SelectedItem as UsbObdAdapterChoice;

    private void ShowSelection()
    {
        _check.IsEnabled = _read.IsEnabled = Selected?.CanConnect == true && _detect.IsEnabled;
        StateChanged?.Invoke();
    }

    private PermissionRequest? FindPermission()
    {
        try
        {
            return _route.Permission(Selected);
        }
        catch (OpenRefusedException ex)
        {
            _result.Text = ex.Message;
            return null;
        }
    }

    private void Detect()
    {
        try
        {
            IReadOnlyList<UsbObdAdapterChoice> found = _route.Find();
            _devices.ItemsSource = found;
            _result.Text = found.Count == 0
                ? "No USB serial device found. Plug the adapter into this PC, then press Detect adapters."
                : "Choose your adapter. Any USB serial cable is listed here, so make sure the port is the OBD adapter's.";
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _devices.ItemsSource = null;
            _result.Text = $"The device list could not be read: {ex.Message}";
        }

        ShowSelection();
    }

    internal async Task CheckAsync()
    {
        if (Selected is not { CanConnect: true, PortName: { } port })
        {
            return;
        }

        _detect.IsEnabled = _devices.IsEnabled = false;
        ShowSelection();
        _result.Text = "Checking the adapter. This can take several seconds…";
        try
        {
            AdapterCheck check = await _route.CheckAsync(port, CancellationToken.None);
            _result.Text = $"{check.Summary}{Environment.NewLine}Nothing was asked of the car, and the link is closed again.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            _result.Text = ex.Message;
            if (ex is OpenRefusedException refused)
            {
                Refused?.Invoke(refused.Reason);
            }
        }
        finally
        {
            _detect.IsEnabled = _devices.IsEnabled = true;
            ShowSelection();
        }
    }
}
