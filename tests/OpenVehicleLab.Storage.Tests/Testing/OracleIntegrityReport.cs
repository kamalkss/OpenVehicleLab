namespace OpenVehicleLab.Storage.Tests;

internal sealed record OracleIntegrityReport(
    bool IsValid,
    string? Violation,
    long CommitCursor,
    int ObservationCount,
    int QualityEventCount,
    int ClockSegmentCount,
    long KnownLostCount,
    bool HasUnknownLoss
);
