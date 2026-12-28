namespace OpenVehicleLab.Core.Export;

/// <summary>What the CSV files cannot say: where the data came from, what is missing and what was left out.</summary>
internal sealed record SavvyCanManifestDocument(
    string ExportFormatVersion,
    string SessionId,
    string Origin,
    string AcquisitionMethod,
    string EvidenceDigest,
    long CommitCursor,
    string RuntimeState,
    string OperationalOutcome,
    string Completeness,
    string[] CompletenessReasons,
    long KnownLostCount,
    long GapRecordCount,
    long FrameCount,
    long RemoteRequestsLeftOut,
    long ErrorFramesLeftOut,
    long UnreadableRecords,
    long OtherRecordsLeftOut,
    SavvyCanExportFile[] Files,
    SavvyCanManifestQualityEvent[] QualityEvents,
    long QualityEventsNotListed,
    string[] Limitations);
