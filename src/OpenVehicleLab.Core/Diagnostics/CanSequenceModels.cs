using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Explicit source context required before the synthetic bench sequence decoder may interpret frame bytes.
/// </summary>
public sealed record CanSequenceFixtureContext(EvidenceOrigin Origin, string FixtureId)
{
    public const string BenchGeneratorFixtureId = "ovl.bench.can-generator.v1";

    public static CanSequenceFixtureContext BenchGenerator { get; } =
        new(EvidenceOrigin.Synthetic, BenchGeneratorFixtureId);
}

/// <summary>
/// One decoded synthetic bench sequence value produced by <see cref="CanSequenceDecoder"/>.
/// </summary>
public sealed record CanSequenceReading(
    ushort Value,
    string Units,
    int Modulus,
    string DefinitionId,
    string DefinitionVersion,
    string FixtureId);

/// <summary>
/// Versioned interpretation observation linked to an exact committed <see cref="CanFrameRow"/> append index.
/// Sequence discontinuities are recorded as interpretation observations independent of wire/device loss counters.
/// </summary>
public sealed record CanSequenceObservation(
    string SessionId,
    int SegmentId,
    ushort BusId,
    long AppendIndex,
    long? PreviousAppendIndex,
    ushort Value,
    ushort? PreviousValue,
    string Units,
    int Modulus,
    string DefinitionId,
    string DefinitionVersion,
    bool HasDiscontinuity,
    int? MissingCountEstimate,
    string? ObservationNote);

/// <summary>
/// Bounded summary of sequence decoding for a replay or preview projection.
/// </summary>
public sealed record CanSequenceProjectionSummary(
    string DefinitionId,
    string DefinitionVersion,
    string Units,
    int Modulus,
    bool ContextApplicable,
    long DecodedCount,
    long DiscontinuityCount,
    long ObservationsNotRetained);

/// <summary>
/// Result of projecting a sequence of <see cref="CanFrameRow"/> instances through <see cref="CanSequenceDecoder"/>.
/// </summary>
public sealed record CanSequenceProjectionResult(
    CanSequenceProjectionSummary Summary,
    IReadOnlyList<CanSequenceObservation> Observations);
