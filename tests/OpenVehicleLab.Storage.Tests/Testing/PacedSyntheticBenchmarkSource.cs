using System.Diagnostics;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

internal sealed class PacedSyntheticBenchmarkSource(int totalCount, int targetRatePerSec)
    : IObservationSource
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
                $"benchmark-{targetRatePerSec}hz",
                "1.0",
                null,
                (ulong)targetRatePerSec
            )
        );

    public async IAsyncEnumerable<SourceEvent> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        var seg = new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000_000);
        yield return new ClockSegmentAnnouncement(seg);
        byte[] payload = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08];
        long tickStep = Math.Max(1, 1_000_000 / targetRatePerSec);
        for (int i = 1; i <= totalCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new RawObservationEvent(
                new ClockTimestamp(seg.SegmentId, i * tickStep),
                OwnedBytes.CopyFrom("raw-v1", payload),
                "sim/bench/frame",
                i
            );
        }

        await Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
