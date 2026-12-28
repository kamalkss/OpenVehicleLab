using System.Collections.Immutable;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Assembly;

/// <summary>
/// Bounded in-memory assembled evidence session (not durable SQLite persistence).
/// </summary>
public sealed record AssembledEvidenceSession(
    Guid RuntimeSessionId,
    DateTimeOffset CreatedUtc,
    string SchemaVersion,
    Provenance Provenance,
    ImmutableArray<RegisteredClockSegment> ClockSegments,
    ImmutableArray<AssembledRecord> Records,
    long TerminalAppendIndex,
    OperationalOutcome OperationalOutcome,
    CompletenessStatus Completeness,
    ImmutableArray<string> CompletenessReasons
)
{
    public int ObservationCount =>
        Records.Count(r => r.Kind is RecordKind.SyntheticSample or RecordKind.RawBytes);
    public int QualityEventCount => Records.Count(r => r.Kind == RecordKind.QualityEvent);
}
