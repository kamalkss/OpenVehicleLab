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

internal sealed class CancellableSlowSource(Action<int> onEmitted) : IObservationSource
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
                "cancellable-slow",
                "1.0",
                null,
                7UL
            )
        );

    public async IAsyncEnumerable<SourceEvent> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        var seg = new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000);
        yield return new ClockSegmentAnnouncement(seg);
        byte[] payload = [0x0A, 0x0B];
        for (int i = 1; i <= 500; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new RawObservationEvent(
                new ClockTimestamp(seg.SegmentId, i * 100),
                OwnedBytes.CopyFrom("raw-v1", payload),
                "sim/engine/rpm",
                i
            );
            onEmitted(i);
            await Task.Delay(1, cancellationToken).ConfigureAwait(false);
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
