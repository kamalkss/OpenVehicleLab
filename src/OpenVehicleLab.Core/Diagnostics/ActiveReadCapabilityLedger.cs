using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// SB14 offline model. Per-responder capability evidence gathered by the reader, kept apart per responder and never
/// merged. Unknown-responder positives have their own bucket. <see cref="ParameterCapabilityView"/> carries no source
/// references, so the contributing reply arrival orders are kept here alongside it.
/// <para>
/// The ledger is bounded. A declaration that would need more entries than remain is dropped whole, and a source
/// reference beyond the per-entry limit is not kept. Both are counted, and <see cref="IsComplete"/> turns false, so a
/// lost record is never silent. Counts themselves (positives, failures) stay exact.
/// </para>
/// <para>
/// Every write returns a receipt. <see cref="Withdraw"/> undoes that write exactly, which the reader uses when a second
/// reply makes the first one ambiguous.
/// </para>
/// </summary>
internal sealed class ActiveReadCapabilityLedger
{
    private readonly Dictionary<(ResponderId Responder, byte Service, byte Parameter), Entry> _entries = [];
    private readonly Dictionary<(byte Service, byte Parameter), int> _unknownPositives = [];
    private readonly int _maxEntries;
    private readonly int _maxSourceRepliesPerEntry;

    public ActiveReadCapabilityLedger(int maxEntries = 4096, int maxSourceRepliesPerEntry = 64)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEntries, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSourceRepliesPerEntry, 1);
        _maxEntries = maxEntries;
        _maxSourceRepliesPerEntry = maxSourceRepliesPerEntry;
    }

    /// <summary>Writes dropped because the ledger had no room for the entries they needed.</summary>
    public int DroppedEntryCount { get; private set; }

    /// <summary>Source references not kept because an entry already held the per-entry maximum.</summary>
    public int DroppedSourceReplyCount { get; private set; }

    /// <summary>False once anything was dropped.</summary>
    public bool IsComplete => DroppedEntryCount == 0 && DroppedSourceReplyCount == 0;

    public bool? Declared(ResponderId responder, byte service, byte parameter) =>
        _entries.TryGetValue((responder, service, parameter), out Entry? entry) ? entry.Declared : null;

    /// <returns>A receipt for the write, or null if it was dropped for lack of room.</returns>
    public ActiveReadLedgerReceipt? RecordDeclaration(ResponderId responder, byte service, byte rangeBase, uint mask, long sourceReply)
    {
        RequireNamed(responder);
        int needed = 0;
        for (int offset = 1; offset <= 0x20; offset++)
        {
            if (!_entries.ContainsKey((responder, service, (byte)(rangeBase + offset))))
            {
                needed++;
            }
        }

        if (_entries.Count + needed > _maxEntries)
        {
            DroppedEntryCount++;
            return null;
        }

        var snapshots = new List<ActiveReadLedgerSnapshot>(0x20);
        for (int offset = 1; offset <= 0x20; offset++)
        {
            byte pid = (byte)(rangeBase + offset);
            (Entry entry, ActiveReadLedgerSnapshot before) = GetOrAdd(responder, service, pid);
            entry.Declared = ObdCapabilityTracker.IsPidBitSet(rangeBase, mask, pid);
            AddSource(entry, sourceReply);
            snapshots.Add(Seal(before, entry));
        }

        return new ActiveReadLedgerReceipt(this, snapshots);
    }

    /// <returns>A receipt for the write, or null if it was dropped for lack of room.</returns>
    public ActiveReadLedgerReceipt? RecordPositive(ResponderId responder, byte service, byte parameter, long sourceReply)
    {
        RequireNamed(responder);
        if (!HasRoom(responder, service, parameter))
        {
            return null;
        }

        (Entry entry, ActiveReadLedgerSnapshot before) = GetOrAdd(responder, service, parameter);
        entry.Positives++;
        entry.ConsecutiveFailures = 0;
        AddSource(entry, sourceReply);
        return Receipt(Seal(before, entry));
    }

    /// <param name="sourceReply">Arrival order of the failed reply, or null for a timeout that had no reply.</param>
    /// <returns>A receipt for the write, or null if it was dropped for lack of room.</returns>
    public ActiveReadLedgerReceipt? RecordFailure(ResponderId responder, byte service, byte parameter, long? sourceReply)
    {
        RequireNamed(responder);
        if (!HasRoom(responder, service, parameter))
        {
            return null;
        }

        (Entry entry, ActiveReadLedgerSnapshot before) = GetOrAdd(responder, service, parameter);
        entry.ConsecutiveFailures++;
        if (sourceReply is long order)
        {
            AddSource(entry, order);
        }

        return Receipt(Seal(before, entry));
    }

    public void RecordUnknownPositive(byte service, byte parameter)
    {
        _unknownPositives[(service, parameter)] = _unknownPositives.GetValueOrDefault((service, parameter)) + 1;
    }

    /// <summary>
    /// Undoes the write the receipt stands for. Throws if an entry was changed after that write, because restoring it
    /// would erase the later evidence; the reader only withdraws inside the response window that made the write.
    /// </summary>
    public void Withdraw(ActiveReadLedgerReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (!ReferenceEquals(receipt.Owner, this))
        {
            throw new ArgumentException("Receipt belongs to another ledger.", nameof(receipt));
        }

        if (receipt.Withdrawn)
        {
            return;
        }

        foreach (ActiveReadLedgerSnapshot snapshot in receipt.Snapshots)
        {
            var key = (snapshot.Responder, snapshot.Service, snapshot.Parameter);
            if (!_entries.TryGetValue(key, out Entry? entry) || entry.Version != snapshot.VersionAfter)
            {
                throw new InvalidOperationException("A ledger entry changed after the write being withdrawn.");
            }
        }

        foreach (ActiveReadLedgerSnapshot snapshot in receipt.Snapshots)
        {
            var key = (snapshot.Responder, snapshot.Service, snapshot.Parameter);
            if (!snapshot.Existed)
            {
                _entries.Remove(key);
                continue;
            }

            Entry entry = _entries[key];
            entry.Declared = snapshot.Declared;
            entry.Positives = snapshot.Positives;
            entry.ConsecutiveFailures = snapshot.ConsecutiveFailures;
            entry.SourceReplies.RemoveRange(snapshot.SourceReplyCount, entry.SourceReplies.Count - snapshot.SourceReplyCount);
            entry.Version = snapshot.VersionAfter + 1;
        }

        receipt.Withdrawn = true;
    }

    public ImmutableArray<long> GetSourceReplies(ResponderId responder, byte service, byte parameter) =>
        _entries.TryGetValue((responder, service, parameter), out Entry? entry) ? [.. entry.SourceReplies] : [];

    public ParameterCapabilityView BuildView(byte service, byte parameter, int failThreshold) =>
        ParameterCapabilityView.Build(
            service,
            parameter,
            _entries
                .Where(e => e.Key.Service == service && e.Key.Parameter == parameter)
                .Select(static e => (e.Key.Responder, e.Value.Declared, e.Value.Positives, e.Value.ConsecutiveFailures)),
            _unknownPositives.GetValueOrDefault((service, parameter)),
            failThreshold);

    private static void RequireNamed(ResponderId responder)
    {
        if (responder.IsUnknown)
        {
            throw new ArgumentException("Unknown-responder evidence is never attributed to a named responder.", nameof(responder));
        }
    }

    private ActiveReadLedgerReceipt Receipt(ActiveReadLedgerSnapshot snapshot) => new(this, [snapshot]);

    private bool HasRoom(ResponderId responder, byte service, byte parameter)
    {
        if (_entries.ContainsKey((responder, service, parameter)) || _entries.Count < _maxEntries)
        {
            return true;
        }

        DroppedEntryCount++;
        return false;
    }

    private void AddSource(Entry entry, long sourceReply)
    {
        if (entry.SourceReplies.Count >= _maxSourceRepliesPerEntry)
        {
            DroppedSourceReplyCount++;
            return;
        }

        entry.SourceReplies.Add(sourceReply);
    }

    private (Entry Entry, ActiveReadLedgerSnapshot Before) GetOrAdd(ResponderId responder, byte service, byte parameter)
    {
        if (_entries.TryGetValue((responder, service, parameter), out Entry? existing))
        {
            return (existing, new ActiveReadLedgerSnapshot(
                responder, service, parameter, Existed: true, existing.Declared, existing.Positives,
                existing.ConsecutiveFailures, existing.SourceReplies.Count, existing.Version));
        }

        var entry = new Entry();
        _entries.Add((responder, service, parameter), entry);
        return (entry, new ActiveReadLedgerSnapshot(
            responder, service, parameter, Existed: false, null, 0, 0, 0, 0));
    }

    private static ActiveReadLedgerSnapshot Seal(ActiveReadLedgerSnapshot before, Entry entry)
    {
        entry.Version++;
        return before with { VersionAfter = entry.Version };
    }

    // Mutable accumulator owned by this ledger only; never exposed.
    private sealed class Entry
    {
        public bool? Declared { get; set; }

        public int Positives { get; set; }

        public int ConsecutiveFailures { get; set; }

        public long Version { get; set; }

        public List<long> SourceReplies { get; } = [];
    }
}
