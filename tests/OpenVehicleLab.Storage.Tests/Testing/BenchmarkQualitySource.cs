using System.Runtime.CompilerServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Storage.Tests;

internal sealed class BenchmarkQualitySource(int totalRecords, int qualityEveryN)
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
                $"benchmark-quality-{totalRecords}",
                "1.0",
                null,
                777UL
            )
        );

    public async IAsyncEnumerable<SourceEvent> ReadAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        var seg = new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000_000);
        yield return new ClockSegmentAnnouncement(seg);
        byte[] payload = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08];
        long seq = 0;
        for (int i = 1; i <= totalRecords; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long ticks = i * 1_000L;
            if (qualityEveryN > 0 && i % qualityEveryN == 0)
            {
                bool isKnown = (i / qualityEveryN) % 2 == 1;
                if (isKnown)
                {
                    seq += 3;
                    yield return new QualityEvent(
                        new ClockTimestamp(seg.SegmentId, ticks),
                        QualityKind.KnownGap,
                        "benchmark-source",
                        knownCount: 2,
                        channel: "sim/bench/frame",
                        sourceSequence: seq,
                        sequenceStart: seq - 2,
                        sequenceEnd: seq - 1
                    );
                }
                else
                {
                    seq += 1;
                    yield return new QualityEvent(
                        new ClockTimestamp(seg.SegmentId, ticks),
                        QualityKind.UnknownGap,
                        "benchmark-source",
                        knownCount: null,
                        channel: "sim/bench/frame",
                        sourceSequence: seq
                    );
                }
            }
            else
            {
                seq += 1;
                yield return new RawObservationEvent(
                    new ClockTimestamp(seg.SegmentId, ticks),
                    OwnedBytes.CopyFrom("raw-v1", payload),
                    "sim/bench/frame",
                    seq
                );
            }
        }

        await Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
