using System.ComponentModel;
using System.IO;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Controls;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>Search for a Bluetooth adapter and check that it answers. Nothing is asked of the car.</summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class BluetoothAdapterView : UserControl, IAdapterView
{
    private readonly BluetoothRoute _route;
    private readonly Button _search = new() { Content = "Search", Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _settings = new() { Content = "Open Bluetooth settings", Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _check = new() { Content = "Check adapter", Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _read = new() { Content = "Read this car", IsEnabled = false };
    private readonly ListBox _devices = new() { Margin = new Thickness(0, 8, 0, 8), MaxHeight = 260 };
    private readonly TextBlock _result = new() { TextWrapping = TextWrapping.Wrap };

    public BluetoothAdapterView(BluetoothRoute route)
    {
        _route = route;
        _devices.DisplayMemberPath = nameof(BluetoothAdapterChoice.Description);

        var buttons = new WrapPanel();
        foreach (UIElement element in new UIElement[] { _search, _settings, _check, _read })
        {
            buttons.Children.Add(element);
        }

        var root = new StackPanel { Margin = new Thickness(14, 4, 14, 14) };
        root.Children.Add(buttons);
        root.Children.Add(_devices);
        root.Children.Add(_result);
        Content = root;

        _search.Click += async (_, _) => await SearchAsync();
        _settings.Click += (_, _) => OpenSettings();
        _check.Click += async (_, _) => await CheckAsync();
        _read.Click += (_, _) =>
        {
            if (Selected is { PortName: { } port })
            {
                ReadRequested?.Invoke(port);
            }
        };
        _devices.SelectionChanged += (_, _) =>
        {
            Permission = FindPermission();
            ShowSelection();
        };
        _result.Text = "Press Search. It lists classic Bluetooth devices and takes about ten seconds. BLE-only devices are not listed.";
    }

    /// <summary>Raised with the COM port when the user wants to read the car through it.</summary>
    public event Action<string>? ReadRequested;

    public event Action? StateChanged;

    public event Action<OpenDenialReason>? Refused;

    public PermissionRequest? Permission { get; private set; }

    public bool IsBusy => !_search.IsEnabled;

    public void SearchAgain() => _ = SearchAsync();

    internal bool HasReadListener => ReadRequested is not null;

    private BluetoothAdapterChoice? Selected => _devices.SelectedItem as BluetoothAdapterChoice;

    private void ShowSelection()
    {
        _check.IsEnabled = _read.IsEnabled = Selected?.CanConnect == true && _search.IsEnabled;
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

    private async Task SearchAsync()
    {
        _search.IsEnabled = false;
        ShowSelection();
        _result.Text = "Searching…";
        try
        {
            IReadOnlyList<BluetoothAdapterChoice> found = await _route.FindAsync(CancellationToken.None);
            _devices.ItemsSource = found;
            _result.Text = found.Count == 0
                ? "Nothing found. The adapter needs power from the car's socket to be seen."
                : "Choose your adapter. If it is not paired, pair it in Windows, then search again.";
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _result.Text = ex.Message;
        }
        finally
        {
            _search.IsEnabled = true;
            ShowSelection();
        }
    }

    private async Task CheckAsync()
    {
        if (Selected is not { PortName: { } port })
        {
            return;
        }

        _search.IsEnabled = _devices.IsEnabled = false;
        ShowSelection();
        _result.Text = "Opening the adapter…";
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
            _search.IsEnabled = _devices.IsEnabled = true;
            ShowSelection();
        }
    }

    private void OpenSettings()
    {
        try
        {
            BluetoothSettings.Open();
        }
        catch (Win32Exception ex)
        {
            _result.Text = $"Windows settings could not be opened: {ex.Message}";
        }
    }
}
