using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

internal sealed class DuplicateClockSegmentSource(int duplicateCount) : IObservationSource
{
    public SourceDescriptor Descriptor { get; } =
        new(TestProvenanceFactory.CreateSynthetic("dup-seg"));

    public async IAsyncEnumerable<SourceEvent> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        var seg = new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000);
        yield return new ClockSegmentAnnouncement(seg);
        yield return new RawObservationEvent(
            new ClockTimestamp(1, 100),
            OwnedBytes.CopyFrom("raw-v1", [0x01]),
            "sim/a",
            1
        );
        for (int i = 0; i < duplicateCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new ClockSegmentAnnouncement(seg);
        }

        yield return new RawObservationEvent(
            new ClockTimestamp(1, 200),
            OwnedBytes.CopyFrom("raw-v1", [0x02]),
            "sim/a",
            2
        );
        await Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
