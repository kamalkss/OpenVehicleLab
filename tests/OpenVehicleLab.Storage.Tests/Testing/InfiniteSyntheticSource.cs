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

internal sealed class InfiniteSyntheticSource(int payloadBytes) : IObservationSource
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
                "infinite-backpressure",
                "1.0",
                null,
                1UL
            )
        );

    public async IAsyncEnumerable<SourceEvent> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        var seg = new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000);
        yield return new ClockSegmentAnnouncement(seg);
        byte[] payload = new byte[payloadBytes];
        long seq = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            seq++;
            yield return new RawObservationEvent(
                new ClockTimestamp(seg.SegmentId, seq * 10),
                OwnedBytes.CopyFrom("raw-v1", payload),
                "sim/load/channel",
                seq
            );
            await Task.Yield();
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
