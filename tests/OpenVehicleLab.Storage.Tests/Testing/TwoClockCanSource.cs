using System.Runtime.CompilerServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>Invented recording with diagnostic replies on the computer's clock (1) and raw frames on the reader's clock (2).</summary>
internal sealed class TwoClockCanSource(params SourceEvent[] events) : IObservationSource
{
    public SourceDescriptor Descriptor { get; } = new(TestProvenanceFactory.CreateSynthetic("two-clock-can"));

    public static ClockSegmentAnnouncement Computer { get; } = new(new ClockSegment(1, "ovl-sim", "host-monotonic", 1_000_000));

    public static ClockSegmentAnnouncement Reader { get; } = new(new ClockSegment(2, "ovl-sim", "esp32-monotonic", 1_000, "boot-1", 1));

    public static ClockSegmentAnnouncement ReaderAfterRestart { get; } = new(new ClockSegment(3, "ovl-sim", "esp32-monotonic", 1_000, "boot-2", 1));

    public static RawObservationEvent Reply(long microseconds, string text) =>
        new(new ClockTimestamp(1, microseconds), OwnedBytes.CopyFrom("ovl.obd.raw.v1", System.Text.Encoding.ASCII.GetBytes(text)), "obd/ecu", null);

    public static RawObservationEvent Frame(int clock, long ticks, uint id, string data, bool extended = false) =>
        Raw(clock, ticks, id, extended, false, false, (byte)(data.Length / 2), Convert.FromHexString(data));

    public static RawObservationEvent Raw(int clock, long ticks, uint id, bool extended, bool remote, bool error, byte dlc, byte[] data) =>
        new(new ClockTimestamp(clock, ticks), new CanRawEnvelopeV1(1, id, extended, remote, error, dlc, [.. data]).Encode(), "can/car-reader/bus1", null);

    public static RawObservationEvent Broken(int clock, long ticks) =>
        new(new ClockTimestamp(clock, ticks), OwnedBytes.CopyFrom(CanRawEnvelopeV1.FormatId, [1, 2, 3]), "can/car-reader/bus1", null);

    public static QualityEvent Lost(int clock, long ticks, long count) =>
        new(new ClockTimestamp(clock, ticks), QualityKind.KnownGap, "car-reader", count, "can/car-reader/bus1");

    public async IAsyncEnumerable<SourceEvent> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (SourceEvent item in events)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return item;
        }

        await Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
