using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>List the installed J2534 drivers and check an interface. Nothing is asked of the car.</summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class J2534AdapterView : UserControl, IAdapterView, IDisposable
{
    private readonly J2534Route _route;
    private readonly CancellationTokenSource _closing = new();
    private readonly Button _detect = new() { Content = "List interfaces", Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _check = new() { Content = "Check adapter", Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _read = new() { Content = "Read this car", IsEnabled = false };
    private readonly ListBox _drivers = new() { Margin = new Thickness(0, 8, 0, 8), MaxHeight = 260 };
    private readonly TextBlock _result = new() { TextWrapping = TextWrapping.Wrap };
    private bool _disposed;

    public J2534AdapterView(J2534Route route)
    {
        _route = route;
        _drivers.DisplayMemberPath = nameof(J2534DriverEntry.Description);
        AutomationProperties.SetName(_drivers, "J2534 drivers installed");

        var buttons = new WrapPanel();
        foreach (UIElement element in new UIElement[] { _detect, _check, _read })
        {
            buttons.Children.Add(element);
        }

        var root = new StackPanel { Margin = new Thickness(14, 4, 14, 14) };
        root.Children.Add(buttons);
        root.Children.Add(_drivers);
        root.Children.Add(_result);
        Content = root;
        _result.Text = "Install the adapter maker's 64-bit J2534 driver first, then press List interfaces. Close other diagnostic programs: an interface serves one at a time.";

        _detect.Click += async (_, _) => await DetectAsync();
        _check.Click += async (_, _) => await CheckAsync();
        _read.Click += (_, _) =>
        {
            if (Selected is { CanConnect: true } driver)
            {
                ReadRequested?.Invoke(driver.Endpoint);
            }
        };
        _drivers.SelectionChanged += (_, _) =>
        {
            Permission = _route.Permission(Selected);
            if (Selected is { } driver && J2534CloneGuard.Caution(driver.Vendor, driver.Name) is { } caution)
            {
                _result.Text = caution;
            }

            ShowSelection();
        };
    }

    /// <summary>Raised with the chosen driver when the user wants to read the car through it.</summary>
    public event Action<J2534Endpoint>? ReadRequested;

    public event Action? StateChanged;

    public event Action<OpenDenialReason>? Refused;

    public PermissionRequest? Permission { get; private set; }

    public bool IsBusy => !_detect.IsEnabled;

    public void SearchAgain() => _ = DetectAsync();

    internal bool IsDisposed => _disposed;

    internal IReadOnlyList<J2534DriverEntry> Found => _drivers.ItemsSource as IReadOnlyList<J2534DriverEntry> ?? [];

    internal string ResultText => _result.Text;

    private J2534DriverEntry? Selected => _drivers.SelectedItem as J2534DriverEntry;

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _closing.Cancel();
            _closing.Dispose();
        }
    }

    private void ShowSelection()
    {
        _check.IsEnabled = _read.IsEnabled = Selected?.CanConnect == true && _detect.IsEnabled;
        StateChanged?.Invoke();
    }

    internal Task DetectAsync() => RunAsync("Reading the list of installed drivers. No driver is loaded…", async token =>
    {
        _drivers.ItemsSource = null;
        IReadOnlyList<J2534DriverEntry> found = await _route.FindAsync(token);
        _drivers.ItemsSource = found;
        J2534DriverEntry[] usable = [.. found.Where(static d => d.CanConnect)];
        if (usable is [var only])
        {
            _drivers.SelectedItem = only;
            return $"Found {only.Vendor} {only.Name} and chose it. Press Check adapter." +
                (J2534CloneGuard.Caution(only.Vendor, only.Name) is { } caution ? Environment.NewLine + caution : string.Empty);
        }

        return found.Count == 0
            ? "No J2534 driver is installed on this PC. Install the one from the adapter's maker, then list again."
            : usable.Length == 0
                ? "No installed driver can be used by this app. Each line says why."
                : "More than one driver can be used. Choose the one for the interface you plugged in.";
    });

    internal Task CheckAsync() => Selected is not { CanConnect: true } driver
        ? Task.CompletedTask
        : RunAsync("Opening the interface. This can take a few seconds…", async token =>
        {
            AdapterCheck check = await _route.CheckAsync(driver.Endpoint, token);
            return $"{check.Summary}{Environment.NewLine}Nothing was asked of the car, and the interface is closed again.";
        });

    /// <summary>Runs one job at a time and shows its result, unless this view was closed meanwhile.</summary>
    private async Task RunAsync(string busy, Func<CancellationToken, Task<string>> job)
    {
        if (_disposed || !_detect.IsEnabled)
        {
            return;
        }

        _detect.IsEnabled = _drivers.IsEnabled = false;
        ShowSelection();
        _result.Text = busy;
        try
        {
            _result.Text = await job(_closing.Token);
        }
        catch (OperationCanceledException) when (_disposed)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _result.Text = ex.Message;
            if (ex is OpenRefusedException refused)
            {
                Refused?.Invoke(refused.Reason);
            }
        }

        _detect.IsEnabled = _drivers.IsEnabled = true;
        ShowSelection();
    }
}
