using System.Runtime.CompilerServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>Plays invented replies of one ECU. The origin is only a label here: no reply ever came from a car.</summary>
internal sealed class ScriptedObdSource(EvidenceOrigin origin, IReadOnlyList<(double Second, byte[] Reply)> replies) : IObservationSource
{
    public SourceDescriptor Descriptor { get; } = new(
        new Provenance(
            origin,
            origin == EvidenceOrigin.Synthetic ? AcquisitionMethod.Generator : AcquisitionMethod.LiveAdapter,
            origin == EvidenceOrigin.Synthetic ? ProvenanceVerification.SyntheticDeclared : ProvenanceVerification.Unverified,
            "ovl.test.scripted",
            "1.0.0"),
        schemaVersion: "1.0",
        maxPayloadBytes: EvidenceLimits.MaxRawPayloadBytes,
        expectedObservationCount: replies.Count);

    public async IAsyncEnumerable<SourceEvent> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        yield return new ClockSegmentAnnouncement(new ClockSegment(1, "ovl.test.scripted", "device-monotonic", 1_000_000));
        for (int i = 0; i < replies.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (double second, byte[] reply) = replies[i];
            var envelope = new ObdRawEnvelopeV1(
                ObdRawPayloadKind.CompleteApplicationPayload, ProvenanceVerification.Unverified, "7E8", (byte)(reply[0] - 0x40), reply[1], null, "test", [.. reply]);
            yield return new RawObservationEvent(new ClockTimestamp(1, (long)(second * 1_000_000)), envelope.Encode(), "obd/raw/test", i + 1);
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
