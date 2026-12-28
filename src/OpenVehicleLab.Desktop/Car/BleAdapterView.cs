using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>Find a Bluetooth LE adapter and check that it answers. Nothing is asked of the car.</summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class BleAdapterView : UserControl, IAdapterView, IDisposable
{
    private readonly BleRoute _route;
    private readonly CancellationTokenSource _closing = new();
    private readonly Button _detect = new() { Content = "Search for adapters", Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _check = new() { Content = "Check adapter", Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _read = new() { Content = "Read this car", IsEnabled = false };
    private readonly ListBox _devices = new() { Margin = new Thickness(0, 8, 0, 8), MaxHeight = 260 };
    private readonly TextBlock _result = new() { TextWrapping = TextWrapping.Wrap };
    private bool _disposed;

    public BleAdapterView(BleRoute route)
    {
        _route = route;
        _devices.DisplayMemberPath = nameof(BleAdapterChoice.Description);
        AutomationProperties.SetName(_devices, "Bluetooth LE devices found");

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
        _result.Text = "Plug the adapter into the car, then press Search for adapters. Close phone apps that use it: most adapters accept one connection.";

        _detect.Click += async (_, _) => await DetectAsync();
        _check.Click += async (_, _) => await CheckAsync();
        _read.Click += (_, _) =>
        {
            if (Selected is { CanConnect: true, Endpoint: { } endpoint })
            {
                ReadRequested?.Invoke(endpoint);
            }
        };
        _devices.SelectionChanged += (_, _) =>
        {
            Permission = _route.Permission(Selected);
            ShowSelection();
        };
    }

    /// <summary>Raised with the chosen device when the user wants to read the car through it.</summary>
    public event Action<BleEndpoint>? ReadRequested;

    public event Action? StateChanged;

    public event Action<OpenDenialReason>? Refused;

    public PermissionRequest? Permission { get; private set; }

    public bool IsBusy => !_detect.IsEnabled;

    public void SearchAgain() => _ = DetectAsync();

    internal bool HasReadListener => ReadRequested is not null;

    internal bool IsDisposed => _disposed;

    internal IReadOnlyList<BleAdapterChoice> Found => _devices.ItemsSource as IReadOnlyList<BleAdapterChoice> ?? [];

    internal int SelectedIndex { set => _devices.SelectedIndex = value; }

    internal bool CanUseSelection => _check.IsEnabled && _read.IsEnabled;

    internal string ResultText => _result.Text;

    private BleAdapterChoice? Selected => _devices.SelectedItem as BleAdapterChoice;

    /// <summary>Stops a check that is still running, which also closes its connection.</summary>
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

    internal Task DetectAsync() => RunAsync($"Searching nearby for {BleRoute.SearchTime.TotalSeconds:0} seconds. Nothing is connected…", async token =>
    {
        _devices.ItemsSource = null;
        BleSearchResult found = await _route.FindAsync(token);
        _devices.ItemsSource = found.Choices;
        BleAdapterChoice[] likely = [.. found.Choices.Where(static c => c is { CanConnect: true, LooksLikeAdapter: true })];
        string hidden = found.HiddenCount == 0 ? string.Empty : $" {found.HiddenCount} unnamed device(s) nearby are not listed.";
        if (likely is [var only])
        {
            _devices.SelectedItem = only;
            return $"Found {only.Name} and chose it. Make sure it is yours, then press Check adapter.{hidden}";
        }

        return (found.Choices.Count == 0
            ? "No adapter found. It needs power from the car's socket, and no phone may be connected to it. Then search again."
            : likely.Length > 1
                ? "More than one device may be an OBD adapter. Choose yours. The nearest is on top."
                : "No device looks like an OBD adapter. If you know its name, choose it. Devices of other people nearby are listed too.") + hidden;
    });

    internal Task CheckAsync() => Selected is not { CanConnect: true, Endpoint: { } endpoint }
        ? Task.CompletedTask
        : RunAsync("Connecting to the adapter. This can take up to a minute…", async token =>
        {
            AdapterCheck check = await _route.CheckAsync(endpoint, token);
            return $"{check.Summary}{Environment.NewLine}Nothing was asked of the car, and the link is closed again.";
        });

    /// <summary>Runs one job at a time and shows its result, unless this view was closed meanwhile.</summary>
    private async Task RunAsync(string busy, Func<CancellationToken, Task<string>> job)
    {
        if (_disposed || !_detect.IsEnabled)
        {
            return;
        }

        _detect.IsEnabled = _devices.IsEnabled = false;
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

        _detect.IsEnabled = _devices.IsEnabled = true;
        ShowSelection();
    }
}
