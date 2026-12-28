using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Core.Replay;

/// <summary>
/// Validated semantic header of a consistent, read-only, terminal evidence snapshot.
/// </summary>
public sealed record EvidenceSnapshotHeader(
    string SessionId,
    string SchemaVersion,
    string CanonicalVersion,
    Provenance Provenance,
    DateTimeOffset CreatedUtc,
    RuntimeSessionState RuntimeState,
    OperationalOutcome OperationalOutcome,
    CompletenessStatus Completeness,
    ImmutableArray<string> CompletenessReasons,
    long CommitCursor,
    ImmutableArray<RegisteredClockSegment> ClockSegments
);
