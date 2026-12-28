using System.Runtime.CompilerServices;
using System.Text;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>
/// An invented recording: one calibration reply, then engine speed as a standard reading, the same value in a broadcast
/// frame and in a service 22 reply, forty times. Nothing here came from a car.
/// </summary>
internal sealed class Wave8RecordingSource : IObservationSource
{
    public const string Calibration = "SYNTH-CAL";
    public const int Samples = 40;

    public SourceDescriptor Descriptor { get; } = new(
        new Provenance(EvidenceOrigin.Synthetic, AcquisitionMethod.Generator, ProvenanceVerification.SyntheticDeclared, "ovl.test.wave8", "1.0.0"),
        schemaVersion: "1.0",
        maxPayloadBytes: EvidenceLimits.MaxRawPayloadBytes,
        expectedObservationCount: 1 + (Samples * 3));

    public async IAsyncEnumerable<SourceEvent> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        yield return new ClockSegmentAnnouncement(new ClockSegment(1, "ovl.test.wave8", "device-monotonic", 1_000_000));
        long sequence = 1;
        byte[] calibration = [0x49, 0x04, 0x01, .. Encoding.ASCII.GetBytes(Calibration.PadRight(16, '\0'))];
        yield return Obd(0, sequence++, calibration, 0x09, 0x04);
        for (int i = 0; i < Samples; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int raw = (800 + (i * 50)) * 4;
            byte high = (byte)(raw >> 8), low = (byte)raw;
            long ticks = (i + 1) * 100_000L;
            yield return Obd(ticks, sequence++, [0x41, 0x0C, high, low], 0x01, 0x0C);
            var frame = new CanRawEnvelopeV1(1, 0x123, false, false, false, 8, [high, low, 0, 0, 0, 0, 0, 0]);
            yield return new RawObservationEvent(new ClockTimestamp(1, ticks + 1_000), frame.Encode(), "can/raw/1", sequence++);
            var reply = new EnhancedDiagnosticRawEnvelopeV1(
                ObdRawPayloadKind.CompleteApplicationPayload, ProvenanceVerification.Unverified, "7E8", 0x22, null, 0x1001, "test", [0x62, 0x10, 0x01, high, low]);
            yield return new RawObservationEvent(new ClockTimestamp(1, ticks + 2_000), reply.Encode(), "uds/raw/test", sequence++);
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static RawObservationEvent Obd(long ticks, long sequence, byte[] reply, byte service, byte parameter)
    {
        var envelope = new ObdRawEnvelopeV1(
            ObdRawPayloadKind.CompleteApplicationPayload, ProvenanceVerification.Unverified, "7E8", service, parameter, null, "test", [.. reply]);
        return new RawObservationEvent(new ClockTimestamp(1, ticks), envelope.Encode(), "obd/raw/test", sequence);
    }
}
