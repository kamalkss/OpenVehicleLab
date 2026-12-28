using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Cli.Commands;

internal sealed record UsbCaptureWorkflowResult(
    RecordingResult Recording,
    bool TriggerSent,
    long HostDeliveredBytes,
    TimeSpan TriggerToRecordingDuration);
