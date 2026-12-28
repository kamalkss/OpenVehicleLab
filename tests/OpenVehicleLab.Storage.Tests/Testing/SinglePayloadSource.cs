using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

internal sealed class SinglePayloadSource(int payloadBytes) : IObservationSource
{
    public SourceDescriptor Descriptor { get; } =
        new(
            new Provenance(
                EvidenceOrigin.Synthetic,
                AcquisitionMethod.Generator,
                ProvenanceVerification.SyntheticDeclared,
                "ovl-sim",
                "1.0.0",
                "ovl-sim",
                "1.0.0",
                "oversize-test",
                "1.0",
                null,
                9UL
            )
        );

    public async IAsyncEnumerable<SourceEvent> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        var seg = new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000);
        yield return new ClockSegmentAnnouncement(seg);
        yield return new RawObservationEvent(
            new ClockTimestamp(seg.SegmentId, 10),
            OwnedBytes.CopyFrom("raw-v1", new byte[payloadBytes]),
            "sim/oversize/payload",
            1
        );
        await Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
