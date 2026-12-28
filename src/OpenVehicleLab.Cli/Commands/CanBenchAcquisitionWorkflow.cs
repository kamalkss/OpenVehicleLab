using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Cli.Commands;

/// <summary>
/// Thin CLI wrapper over <see cref="PassiveCanCaptureWorkflow"/> preserving CLI result semantics.
/// </summary>
internal static class CanBenchAcquisitionWorkflow
{
    public static async Task<UsbCaptureWorkflowResult> RunAsync(
        Stream transport,
        ISessionStore store,
        string sessionId,
        int bitrateBps,
        byte busId,
        Action closeTransport,
        CancellationToken captureStopToken,
        CancellationToken hardAbortToken,
        TimeSpan? cleanupDeadline = null)
    {
        PassiveCanCaptureResult result = await PassiveCanCaptureWorkflow.RunAsync(
            transport,
            store,
            sessionId,
            bitrateBps,
            busId,
            closeTransport,
            captureStopToken,
            hardAbortToken,
            cleanupDeadline).ConfigureAwait(false);

        return new UsbCaptureWorkflowResult(
            result.Recording,
            result.TriggerSent,
            result.HostDeliveredBytes,
            result.TriggerToRecordingDuration);
    }
}
