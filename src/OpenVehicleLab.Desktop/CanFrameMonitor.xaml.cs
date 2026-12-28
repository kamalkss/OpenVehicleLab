using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.Acquisition;
using OpenVehicleLab.Desktop.Sessions;

namespace OpenVehicleLab.Desktop;

/// <summary>Bounded read-only raw CAN frame view. Presentation only: all state lives in <see cref="CanFrameViewModel"/>.</summary>
public partial class CanFrameMonitor : UserControl, IDisposable
{
    private readonly CanFrameViewModel _model = new();
    private ClosedPolicyHostConfig _closedPolicyHost = ClosedPolicyHostConfig.CreateLockedDefault();
    private bool _rendering;

    public CanFrameMonitor()
    {
        InitializeComponent();
        _model.Changed += (_, _) => Render();
        IdTable.Selected += OnIdSelected;
        Unloaded += (_, _) => _model.CancelPending();
        Render();
    }

    public void Dispose()
    {
        _model.Dispose();
        GC.SuppressFinalize(this);
    }

    internal Func<string?>? ActiveWorkspace { get; set; }
    internal Func<SessionReference?>? ActiveSession { get; set; }
    internal Action<string>? Announce { get; set; }

    internal CanFrameViewModel Model => _model;

    internal ClosedPolicyHostConfig ClosedPolicyHost
    {
        get => _closedPolicyHost;
        set => _closedPolicyHost = value ?? ClosedPolicyHostConfig.CreateLockedDefault();
    }

    internal Task<ClosedPolicyStartResult> StartClosedPolicyCaptureAsync(
        OpenScope scope,
        ClosedPolicyEndpointDescriptor selectedEndpoint,
        string workspaceRoot,
        string sessionId,
        TimeSpan requiredDuration,
        int bitrateBps = 500_000,
        byte busId = 1,
        TimeSpan? cleanupDeadline = null,
        TimeSpan? hardShutdownDeadline = null,
        RecordingOptions? recordingOptions = null) =>
        _model.CaptureController.StartClosedPolicyCaptureAsync(
            _closedPolicyHost,
            scope,
            selectedEndpoint,
            workspaceRoot,
            sessionId,
            requiredDuration,
            bitrateBps,
            busId,
            cleanupDeadline,
            hardShutdownDeadline,
            recordingOptions);

    internal bool RequestStopCapture() => _model.RequestStopCapture();

    internal Task HandleDeviceRemovalAsync(string? portOrDeviceInstanceId = null, TimeSpan? deadline = null) =>
        _model.CaptureController.NotifyDeviceRemovedAsync(portOrDeviceInstanceId, deadline);

    internal Task HandleSystemSuspendAsync(TimeSpan? deadline = null) =>
        _model.CaptureController.NotifySystemSuspendAsync(deadline);

    internal Task ShutdownAsync(TimeSpan? deadline = null) =>
        _model.CaptureController.AbortAsync(deadline);

    private bool IsShown => Visibility == Visibility.Visible;

    /// <summary>Shows the frames of the active session when one is open and nothing is loaded yet.</summary>
    internal async Task ActivateAsync()
    {
        SessionReference? session = ActiveSession?.Invoke();
        await _model.SetActiveSessionAsync(session?.WorkspaceRoot, session?.SessionId, visible: true).ConfigureAwait(true);
    }

    /// <summary>Called by the window after a different session became active. Clears at once; loads only when the view is shown.</summary>
    internal async void OnActiveSessionChanged(SessionReference? session)
    {
        try
        {
            await _model.SetActiveSessionAsync(session?.WorkspaceRoot, session?.SessionId, IsShown).ConfigureAwait(true);
        }
        catch (ObjectDisposedException)
        {
            // The window is closing; nothing is left to show.
        }
    }

    private async void LoadActiveClicked(object sender, RoutedEventArgs e)
    {
        if (ActiveSession?.Invoke() is not { WorkspaceRoot: { } workspace } session)
        {
            StatusText.Text = "Open a session first, or record the synthetic CAN demo.";
            return;
        }

        await _model.LoadAsync(workspace, session.SessionId).ConfigureAwait(true);
    }

    private async void RecordDemoClicked(object sender, RoutedEventArgs e)
    {
        string workspace = ActiveWorkspace?.Invoke() is { Length: > 0 } active
            ? active
            : System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ovl-desktop-demo");
        RecordDemoButton.IsEnabled = false;
        try
        {
            await _model.RecordDemoAndLoadAsync(workspace).ConfigureAwait(true);
        }
        finally
        {
            RecordDemoButton.IsEnabled = true;
        }
    }

    private async void GoToClicked(object sender, RoutedEventArgs e) => await GoToTypedAsync().ConfigureAwait(true);

    private async void GoToKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await GoToTypedAsync().ConfigureAwait(true);
        }
    }

    private async Task GoToTypedAsync()
    {
        string message = await _model.GoToAsync(GoToInput.Text).ConfigureAwait(true);
        if (!message.StartsWith("Showing", StringComparison.Ordinal))
        {
            StatusText.Text = message;
        }
    }

    private void FrameSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_rendering && FramesGrid.SelectedItem is CanFrameDisplayRow row)
        {
            _model.SelectAppendIndex(row.AppendIndex);
        }
    }

    private async void PreviousClicked(object sender, RoutedEventArgs e) => await _model.PreviousPageAsync().ConfigureAwait(true);

    private async void NextClicked(object sender, RoutedEventArgs e) => await _model.NextPageAsync().ConfigureAwait(true);

    private void FrameActivated(object sender, MouseButtonEventArgs e)
    {
        if (FramesGrid.SelectedItem is CanFrameDisplayRow row)
        {
            _model.SelectAppendIndex(row.AppendIndex);
            Announce?.Invoke($"Raw CAN record at append index {row.AppendIndex} (session {_model.LoadedSessionId}).");
        }
    }

    private void Render()
    {
        _rendering = true;
        try
        {
            StatusText.Text = _model.Status;
            SummaryText.Text = _model.SummaryText;
            MonitorStateText.Text = _model.CaptureStateText;
            CommitCursorText.Text = _model.CommitCursorText;
            KeysGrid.ItemsSource = _model.Keys;
            FramesGrid.ItemsSource = _model.Page;
            if (_model.Detail is { } detail)
            {
                FramesGrid.SelectedItem = _model.Page.FirstOrDefault(r => r.AppendIndex == detail.AppendIndex);
                if (FramesGrid.SelectedItem is { } selected)
                {
                    FramesGrid.ScrollIntoView(selected);
                }
            }

            PreviousButton.IsEnabled = _model.CanGoPrevious;
            NextButton.IsEnabled = _model.CanGoNext;
            PageText.Text = _model.Page.Count == 0 ? "no frames" : $"rows {_model.FirstShownRow}-{_model.FirstShownRow + _model.Page.Count - 1} of {_model.TotalRows}";
            DetailText.Text = _model.Detail is { } d
                ? string.Join(
                    Environment.NewLine,
                    $"Session:        {d.SessionId}",
                    $"Segment:        {d.Segment}",
                    $"Append index:   {d.AppendIndex}",
                    $"Ticks:          {d.Ticks}",
                    $"Source seq.:    {d.SourceSequence}",
                    $"Format:         {d.Format}",
                    $"Raw envelope:   {(d.RawEnvelopeHex.Length == 0 ? "(empty)" : d.RawEnvelopeHex)}",
                    $"Validity:       {d.Validity}",
                    $"Sequence:       {_model.DetailSequence ?? "(none)"}")
                : "Select a row, or enter an append index, to see its stored record.";
            RenderTools();
        }
        finally
        {
            _rendering = false;
        }
    }
}
