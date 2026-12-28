namespace OpenVehicleLab.Desktop.Lifecycle;

/// <summary>
/// Window-owned 10-state acquisition and persistence lifecycle state for desktop monitoring.
/// </summary>
/// <remarks>
/// Explicit state mapping to <see cref="OpenVehicleLab.Core.Diagnostics.ElmAcquisitionState"/> (adapter/transport)
/// and <see cref="OpenVehicleLab.Core.Assembly.RuntimeSessionState"/> (<c>RecordingCoordinator</c>):
/// <list type="bullet">
/// <item><description><see cref="Idle"/>: Adapter is <c>Disconnected</c> or <c>Ready</c> with no active recording run.</description></item>
/// <item><description><see cref="Connecting"/>: Adapter is <c>Connecting</c> (allowlisted init and PID discovery).</description></item>
/// <item><description><see cref="Starting"/>: Adapter transitions <c>Ready</c> to <c>Recording</c>; SQLite session enters <c>Created</c>/<c>MarkRecordingAsync</c>.</description></item>
/// <item><description><see cref="Recording"/>: Adapter is <c>Recording</c>; SQLite session is <c>Recording</c>.</description></item>
/// <item><description><see cref="Stopping"/>: Stop/shutdown requested; intake cancellation signalled (adapter <c>Stopping</c> boundary).</description></item>
/// <item><description><see cref="Draining"/>: Source stopped (<c>ElmAcquisitionState.Ready</c>); <c>RecordingCoordinator</c> drains bounded ingress (<c>RuntimeSessionState.Draining</c>).</description></item>
/// <item><description><see cref="Finalizing"/>: <c>RecordingCoordinator</c> commits terminal state via <c>FinalizeAsync</c> and optional reconciliation.</description></item>
/// <item><description><see cref="Completed"/>: Run ended cleanly without fault; adapter is <c>Ready</c> or <c>Disconnected</c>; SQLite session is <c>Finalized</c>.</description></item>
/// <item><description><see cref="Faulted"/>: Connection, acquisition, drain, or finalization failed; adapter is <c>Faulted</c>/<c>Ready</c> or SQLite session is <c>Faulted</c>.</description></item>
/// <item><description><see cref="Disposed"/>: Terminal controller state after <c>ShutdownAsync</c> or <c>DisposeAsync</c>.</description></item>
/// </list>
/// </remarks>
public enum AcquisitionLifecycleState
{
    Idle = 0,
    Connecting = 1,
    Starting = 2,
    Recording = 3,
    Stopping = 4,
    Draining = 5,
    Finalizing = 6,
    Completed = 7,
    Faulted = 8,
    Disposed = 9,
}
