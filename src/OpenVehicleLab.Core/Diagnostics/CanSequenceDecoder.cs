using System.Buffers.Binary;
using System.Globalization;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Fixture-only decoder for the ESP32 bench CAN generator (<c>firmware/esp32_bench_can_generator/main/app_main.cpp</c>).
/// Decodes standard 11-bit ID <c>0x100</c>, non-RTR, non-error, exact <c>DLC == 8</c> frames under an explicit
/// synthetic fixture context: unsigned little-endian bytes <c>0..1</c>, units <c>count</c>, modulo <c>65536</c>.
/// </summary>
public static class CanSequenceDecoder
{
    public const string DefinitionId = "ovl.bench.seq.v1";
    public const string DefinitionVersion = "1.0.0";
    public const uint BenchCanId = 0x100u;
    public const byte RequiredDlc = 8;
    public const string Units = "count";
    public const int Modulus = 65_536;

    /// <summary>
    /// Attempts to decode one <see cref="CanRawEnvelopeV1"/> using the explicit synthetic fixture context.
    /// Returns <see langword="false"/> and <see langword="null"/> whenever the context or frame shape does not match;
    /// never guesses or substitutes <c>0</c>.
    /// </summary>
    public static bool TryDecode(
        CanRawEnvelopeV1? envelope,
        CanSequenceFixtureContext? context,
        out CanSequenceReading? reading)
    {
        reading = null;
        if (!IsContextApplicable(context) || envelope is null)
        {
            return false;
        }

        if (envelope.IsExtended
            || envelope.IsRemoteRequest
            || envelope.IsErrorFrame
            || envelope.CanId != BenchCanId
            || envelope.Dlc != RequiredDlc
            || envelope.Data.Length != RequiredDlc)
        {
            return false;
        }

        ushort value = BinaryPrimitives.ReadUInt16LittleEndian(envelope.Data.AsSpan(0, 2));
        reading = new CanSequenceReading(
            value,
            Units,
            Modulus,
            DefinitionId,
            DefinitionVersion,
            context!.FixtureId);
        return true;
    }

    /// <summary>
    /// Projects an ordered sequence of <see cref="CanFrameRow"/> items for preview or standalone inspection
    /// without mutating any raw evidence.
    /// </summary>
    public static CanSequenceProjectionResult Project(
        IEnumerable<CanFrameRow> rows,
        CanSequenceFixtureContext? context,
        int maxObservations = CanFrameProjectionOptions.DefaultMaxRetainedRows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentOutOfRangeException.ThrowIfNegative(maxObservations);

        var accumulator = new SequenceAccumulator(context, maxObservations);
        foreach (CanFrameRow row in rows)
        {
            accumulator.Observe(row);
        }

        return accumulator.Build();
    }

    internal static bool IsContextApplicable(CanSequenceFixtureContext? context) =>
        context is not null
        && context.Origin == EvidenceOrigin.Synthetic
        && string.Equals(context.FixtureId, CanSequenceFixtureContext.BenchGeneratorFixtureId, StringComparison.Ordinal);

    internal sealed class SequenceAccumulator(CanSequenceFixtureContext? context, int maxObservations)
    {
        private readonly bool _applicable = IsContextApplicable(context);
        private readonly Dictionary<(int SegmentId, ushort BusId), (long AppendIndex, ushort Value)> _previousByStream = [];
        private readonly List<CanSequenceObservation> _observations = [];
        private long _decodedCount;
        private long _discontinuityCount;
        private long _observationsNotRetained;

        public void Observe(CanFrameRow row)
        {
            if (!_applicable || row.Validity != CanFrameValidity.Valid || row.Envelope is not { } envelope)
            {
                return;
            }

            if (!TryDecode(envelope, context, out CanSequenceReading? reading) || reading is null)
            {
                return;
            }

            _decodedCount++;
            var streamKey = (row.SegmentId, envelope.BusId);
            long? previousAppendIndex = null;
            ushort? previousValue = null;
            bool hasDiscontinuity = false;
            int? missingCountEstimate = null;
            string? note = null;

            if (_previousByStream.TryGetValue(streamKey, out (long AppendIndex, ushort Value) prev))
            {
                previousAppendIndex = prev.AppendIndex;
                previousValue = prev.Value;
                ushort expected = unchecked((ushort)((prev.Value + 1) % Modulus));
                if (reading.Value != expected)
                {
                    hasDiscontinuity = true;
                    _discontinuityCount++;
                    int missing = (reading.Value - prev.Value - 1) & 0xFFFF;
                    missingCountEstimate = missing;
                    note = string.Create(
                        CultureInfo.InvariantCulture,
                        $"Sequence discontinuity: expected {expected}, observed {reading.Value} (requires explanation; independent of device loss counters)");
                }
            }

            _previousByStream[streamKey] = (row.AppendIndex, reading.Value);

            if (_observations.Count < maxObservations)
            {
                _observations.Add(new CanSequenceObservation(
                    row.SessionId,
                    row.SegmentId,
                    envelope.BusId,
                    row.AppendIndex,
                    previousAppendIndex,
                    reading.Value,
                    previousValue,
                    reading.Units,
                    reading.Modulus,
                    reading.DefinitionId,
                    reading.DefinitionVersion,
                    hasDiscontinuity,
                    missingCountEstimate,
                    note));
            }
            else
            {
                _observationsNotRetained++;
            }
        }

        public CanSequenceProjectionResult Build() => new(
            new CanSequenceProjectionSummary(
                DefinitionId,
                DefinitionVersion,
                Units,
                Modulus,
                _applicable,
                _decodedCount,
                _discontinuityCount,
                _observationsNotRetained),
            [.. _observations]);
    }
}
