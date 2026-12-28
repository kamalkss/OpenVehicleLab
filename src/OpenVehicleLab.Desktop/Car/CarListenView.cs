using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Acquisition;
using OpenVehicleLab.Desktop.Can;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>
/// Sixty seconds of listening to a parked car. It shows raw frames and counts only: no car signal is confirmed yet,
/// so no frame is turned into a speed, a temperature or any other value.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class CarListenView : UserControl, IDisposable
{
    private readonly PassiveCanMonitorController _controller = new();
    private readonly CarProfile _car;
    private readonly Func<ClosedPolicyHostConfig> _host;
    private readonly Func<ClosedPolicyEndpointDescriptor> _endpoint;
    private readonly Action<string, string> _openRecording;
    private readonly Button _start = new() { Content = $"Listen for {CarListenCapture.Limit.TotalSeconds:0} seconds" };
    private readonly Button _stop = new() { Content = "Stop", IsEnabled = false, Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _open = new() { Content = "Open recording", IsEnabled = false, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBlock _counts = new() { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly CanIdTableView _frames = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly Stopwatch _elapsed = new();
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private string? _sessionId;

    public CarListenView(
        CarProfile car,
        Func<ClosedPolicyHostConfig> host,
        Func<ClosedPolicyEndpointDescriptor> endpoint,
        Action<string, string> openRecording)
    {
        _car = car;
        _host = host;
        _endpoint = endpoint;
        _openRecording = openRecording;

        var buttons = new WrapPanel();
        foreach (UIElement element in new UIElement[] { _start, _stop, _open })
        {
            buttons.Children.Add(element);
        }

        var top = new StackPanel();
        top.Children.Add(buttons);
        top.Children.Add(_counts);
        top.Children.Add(_message);

        var root = new DockPanel { Margin = new Thickness(14, 0, 14, 14) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(_frames);
        Content = root;

        _start.Click += async (_, _) => await ListenAsync();
        _stop.Click += (_, _) => _controller.RequestStop();
        _open.Click += (_, _) =>
        {
            if (_sessionId is not null)
            {
                _openRecording(Workspace, _sessionId);
            }
        };
        _refresh.Tick += (_, _) => Show(_controller.GetSnapshot());
    }

    /// <summary>Real recordings stay in the person's own folder, outside any Git tree.</summary>
    private static string Workspace => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OpenVehicleLab-car-workspace");

    public event Action<bool>? ListeningChanged;

    public event Action<OpenDenialReason>? Refused;

    public bool IsListening { get; private set; }

    internal bool IsDisposed { get; private set; }

    internal async Task ListenAsync()
    {
        ClosedPolicyHostConfig host;
        ClosedPolicyEndpointDescriptor endpoint;
        try
        {
            host = _host();
            endpoint = _endpoint();
        }
        catch (Exception ex) when (ex is InvalidOperationException or OpenRefusedException)
        {
            _message.Text = ex.Message;
            if (ex is OpenRefusedException refused)
            {
                Refused?.Invoke(refused.Reason);
            }

            return;
        }

        SetListening(true);
        _message.Text = "Listening. Nothing is sent to the car.";
        _counts.Text = string.Empty;
        _frames.Show([]);
        _sessionId = null;
        try
        {
            Directory.CreateDirectory(Workspace);
            CarListenResult result = await Task.Run(() => CarListenCapture.RunAsync(
                _controller, host, _car, endpoint, Workspace, DateTimeOffset.UtcNow));
            _elapsed.Stop();
            if (result.Started)
            {
                Show(_controller.GetSnapshot());
                _sessionId = result.FrameCount > 0 ? result.SessionId : null;
                _message.Text = result.Message;
            }
            else
            {
                _message.Text = result.Message;
                if (result.Refusal != OpenDenialReason.None)
                {
                    Refused?.Invoke(result.Refusal);
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _message.Text = $"Listening failed: {ex.Message}";
        }
        finally
        {
            SetListening(false);
        }
    }

    private void SetListening(bool listening)
    {
        IsListening = listening;
        _start.IsEnabled = !listening;
        _stop.IsEnabled = listening;
        _open.IsEnabled = !listening && _sessionId is not null;
        if (listening)
        {
            _elapsed.Restart();
            _refresh.Start();
        }
        else
        {
            _elapsed.Stop();
            _refresh.Stop();
        }

        ListeningChanged?.Invoke(listening);
    }

    private void Show(PassiveCanMonitorSnapshot snapshot)
    {
        double seconds = _elapsed.Elapsed.TotalSeconds;
        int frames = Math.Max(snapshot.ProvisionalFrameCount, snapshot.ConfirmedObservationCount);
        string lost = snapshot.HasUnknownLoss
            ? "some frames were lost, number unknown"
            : $"{snapshot.KnownLostCount} lost";
        _counts.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{seconds:0} s   |   {frames} frames   |   {(seconds > 0 ? frames / seconds : 0):0} per second   |   {lost}");
        _frames.Show(_controller.ReadLiveIds());
    }

    /// <summary>Stops listening within the controller's deadline.</summary>
    internal Task ShutdownAsync() => _controller.DisposeAsync().AsTask();

    public void Dispose()
    {
        IsDisposed = true;
        _refresh.Stop();
        _ = ShutdownAsync();
        GC.SuppressFinalize(this);
    }
}
