namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// SB14 offline model. Proof of one ledger write, held by the reader for the length of a response window so that the
/// write can be withdrawn if a second reply shows it may have been stale (14.6). Valid for one withdrawal only.
/// </summary>
internal sealed class ActiveReadLedgerReceipt
{
    internal ActiveReadLedgerReceipt(ActiveReadCapabilityLedger owner, IReadOnlyList<ActiveReadLedgerSnapshot> snapshots)
    {
        Owner = owner;
        Snapshots = snapshots;
    }

    internal ActiveReadCapabilityLedger Owner { get; }

    internal IReadOnlyList<ActiveReadLedgerSnapshot> Snapshots { get; }

    internal bool Withdrawn { get; set; }
}
