namespace OpenVehicleLab.Storage.Sqlite;

internal sealed record CommittedEvidenceSummary(
    int ObservationCount,
    int QualityEventCount,
    int ClockSegmentCount,
    long KnownLostCount,
    bool HasUnknownLoss,
    bool HasPersistedLossEvent
);
