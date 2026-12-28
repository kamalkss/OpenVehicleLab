namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// SB14 offline model. State of one ledger entry as it was just before a write, kept so that the write can be withdrawn.
/// <see cref="VersionAfter"/> is the entry's version once the write was applied; a withdrawal is refused if the entry
/// has been changed again since.
/// </summary>
internal readonly record struct ActiveReadLedgerSnapshot(
    ResponderId Responder,
    byte Service,
    byte Parameter,
    bool Existed,
    bool? Declared,
    int Positives,
    int ConsecutiveFailures,
    int SourceReplyCount,
    long VersionAfter);
