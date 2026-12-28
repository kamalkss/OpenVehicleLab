using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Recording;

public sealed record SessionInspectionSnapshot(
    string SessionId,
    string SchemaVersion,
    Provenance Provenance,
    DateTimeOffset CreatedUtc,
    RuntimeSessionState RuntimeState,
    OperationalOutcome? OperationalOutcome,
    CompletenessStatus Completeness,
    ImmutableArray<string> CompletenessReasons,
    long CommitCursor,
    int ObservationCount,
    int QualityEventCount,
    int ClockSegmentCount,
    long KnownLostCount,
    bool HasUnknownLoss,
    string EffectiveJournalMode
);
