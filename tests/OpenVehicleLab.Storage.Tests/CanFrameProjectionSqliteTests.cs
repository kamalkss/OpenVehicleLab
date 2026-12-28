using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>
/// SB07: the raw CAN projection is driven through a real recorder and a real SQLite workspace using only the synthetic
/// scenario. No physical adapter is constructed anywhere in this fixture.
/// </summary>
[TestFixture]
public sealed class CanFrameProjectionSqliteTests : IDisposable
{
    private const string SessionId = "can-replay-01";

    private TempWorkspace _workspace = null!;
    private SqliteSessionStore _store = null!;
    private AssembledEvidenceSession _committed = null!;
    private CanFrameProjection _projection = null!;

    [OneTimeSetUp]
    public async Task RecordSyntheticSession()
    {
        _workspace = new TempWorkspace("ovl-can-projection");
        _store = new SqliteSessionStore(_workspace.RootPath);
        await using var source = new SyntheticCanRawReplaySource();
        RecordingResult result = await RecordingCoordinator.RecordAsync(source, _store, RecordingOptions.Default, SessionId);
        Assert.That(result.FinalizationConfirmed, Is.True, result.FailureDetail);

        _committed = await _store.ReadCommittedSessionAsync(SessionId);
        _projection = await BuildAsync();
    }

    public void Dispose() => _workspace?.Dispose();

    [Test]
    public void StandardAndExtended0x100AreDistinctKeysWithTheirOwnBytes()
    {
        CanFrameKeySummary standard = KeySummary(isExtended: false, 0x100, CanFrameType.Data);
        CanFrameKeySummary extended = KeySummary(isExtended: true, 0x100, CanFrameType.Data);

        Assert.That(standard.Key, Is.Not.EqualTo(extended.Key));
        Assert.That(standard.FrameCount, Is.EqualTo(3));
        Assert.That(extended.FrameCount, Is.EqualTo(2));
        Assert.That(standard.LastData.ToArray(), Is.EqualTo(new byte[] { 0x00, 0x00 }));
        Assert.That(extended.LastData.ToArray(), Is.EqualTo(new byte[] { 0x03, 0x41, 0x0C, 0x7F }));
        Assert.That(standard.Key.IdText, Is.EqualTo("0x100"));
        Assert.That(extended.Key.IdText, Is.EqualTo("0x00000100"));
    }

    [Test]
    public void ObservedRateFollowsTheDataPathFormula()
    {
        CanObservedRate standard = KeySummary(false, 0x100, CanFrameType.Data).Rate;

        // Frames at 0, 10,000 and 20,000 us: (3 - 1) x 1,000,000 / 20,000 = 100 Hz.
        Assert.That(standard.State, Is.EqualTo(CanRateState.Measured));
        Assert.That(standard.Hertz, Is.EqualTo(100.0).Within(1e-9));
        Assert.That(KeySummary(true, 0x100, CanFrameType.Data).Rate.Hertz, Is.EqualTo(100.0).Within(1e-9));
    }

    [Test]
    public void EqualTicksGiveUnknownRateAndNotZero()
    {
        CanFrameKeySummary zeroDlc = KeySummary(false, 0x300, CanFrameType.Data);

        Assert.That(zeroDlc.FrameCount, Is.EqualTo(2));
        Assert.That(zeroDlc.Rate.State, Is.EqualTo(CanRateState.Unknown));
        Assert.That(zeroDlc.Rate.Hertz, Is.Null);
        Assert.That(zeroDlc.Rate.Reason, Does.Contain("equal"));
    }

    [Test]
    public void SingleFrameKeyHasUnknownRate()
    {
        CanFrameKeySummary rtr = KeySummary(false, 0x200, CanFrameType.RemoteRequest);

        Assert.That(rtr.FrameCount, Is.EqualTo(1));
        Assert.That(rtr.Rate.State, Is.EqualTo(CanRateState.Unknown));
        Assert.That(rtr.Rate.Hertz, Is.Null);
    }

    [Test]
    public void InvalidEnvelopeInsideTheSpanMakesTheRateIncompleteWithoutHidingNeighbours()
    {
        CanFrameKeySummary key = KeySummary(false, 0x400, CanFrameType.Data);

        Assert.That(key.FrameCount, Is.EqualTo(2));
        Assert.That(key.Rate.State, Is.EqualTo(CanRateState.Incomplete));
        Assert.That(key.Rate.Hertz, Is.EqualTo(100.0).Within(1e-9));
        Assert.That(_projection.Summary.InvalidEnvelopeCount, Is.EqualTo(1));
    }

    [Test]
    public void RemoteRequestCarriesNoDataEvenWithNonZeroDlc()
    {
        CanFrameRow rtr = _projection.Rows.Single(r => r.Key is { FrameType: CanFrameType.RemoteRequest });

        Assert.That(rtr.Validity, Is.EqualTo(CanFrameValidity.Valid));
        Assert.That(rtr.Envelope!.Dlc, Is.EqualTo(8));
        Assert.That(rtr.Envelope.Data, Is.Empty);
        Assert.That(rtr.Key!.Value.CanId, Is.EqualTo(0x200u));
    }

    [Test]
    public void ZeroDlcFramesAreValidDataFramesWithNoBytes()
    {
        CanFrameRow[] rows = _projection.Rows.Where(r => r.Key is { CanId: 0x300 }).ToArray();

        Assert.That(rows, Has.Length.EqualTo(2));
        Assert.That(rows.All(r => r.Validity == CanFrameValidity.Valid && r.Envelope!.Dlc == 0 && r.Envelope.Data.IsEmpty), Is.True);
    }

    [Test]
    public void UnsupportedFormatAndInvalidEnvelopeAreRowsWithReasonsAndNoKey()
    {
        CanFrameRow unsupported = _projection.Rows.Single(r => r.Validity == CanFrameValidity.UnsupportedFormat);
        CanFrameRow invalid = _projection.Rows.Single(r => r.Validity == CanFrameValidity.InvalidEnvelope);

        Assert.That(unsupported.PayloadFormatId, Is.EqualTo("ovl.can.raw.v2"));
        Assert.That(unsupported.Envelope, Is.Null);
        Assert.That(unsupported.Key, Is.Null);
        Assert.That(invalid.InvalidReason, Is.Not.Empty);
        Assert.That(invalid.Envelope, Is.Null);
        Assert.That(_projection.Summary.UnsupportedFormatCount, Is.EqualTo(1));
    }

    [Test]
    public void EveryRowKeepsItsStoredPayloadBytesForTheDetailView()
    {
        CanFrameRow invalid = _projection.Rows.Single(r => r.Validity == CanFrameValidity.InvalidEnvelope);
        CanFrameRow unsupported = _projection.Rows.Single(r => r.Validity == CanFrameValidity.UnsupportedFormat);
        CanFrameRow valid = _projection.Rows.First(r => r.Validity == CanFrameValidity.Valid);

        Assert.That(invalid.RawPayloadHead.ToArray(), Is.EqualTo(new byte[] { 0x4F, 0x56, 0x4C }));
        Assert.That(unsupported.RawPayloadHead.ToArray(), Is.EqualTo(new byte[] { 0x01, 0x02, 0x03 }));
        Assert.That(valid.RawPayloadHead.ToArray(), Is.EqualTo(valid.Envelope!.Encode().AsSpan().ToArray()));
        Assert.That(valid.RawPayloadHead.Length, Is.EqualTo(valid.PayloadLength));
    }

    [Test]
    public void ErrorFramesAreCountedSeparatelyAndNotAsKeys()
    {
        Assert.That(_projection.Summary.ErrorFrameCount, Is.EqualTo(1));
        Assert.That(_projection.Summary.Keys.Any(k => k.Key.FrameType == CanFrameType.Error), Is.False);
        Assert.That(_projection.Rows.Count(r => r.Key is { FrameType: CanFrameType.Error }), Is.EqualTo(1));
    }

    [Test]
    public void EvidenceRecordIsSkippedAsMeasurementButKeepsItsAppendPosition()
    {
        long[] evidenceIndices = [.. _committed.Records.Where(r => r.Kind == RecordKind.EvidenceRecord).Select(r => r.AppendIndex)];
        Assert.That(evidenceIndices, Has.Length.EqualTo(1));

        Assert.That(_projection.Summary.EvidenceRecordCount, Is.EqualTo(1));
        Assert.That(_projection.Summary.EvidenceRecordAppendIndices, Is.EqualTo(evidenceIndices.ToImmutableArray()));
        Assert.That(_projection.Rows.Any(r => r.AppendIndex == evidenceIndices[0]), Is.False);

        // The evidence record sits between the extended frame at 15,000 and the standard frame at 20,000.
        CanFrameRow before = _projection.Rows.Last(r => r.AppendIndex < evidenceIndices[0]);
        CanFrameRow after = _projection.Rows.First(r => r.AppendIndex > evidenceIndices[0]);
        Assert.That(before.Ticks, Is.EqualTo(15_000));
        Assert.That(after.Ticks, Is.EqualTo(20_000));
        Assert.That(after.AppendIndex, Is.GreaterThan(before.AppendIndex + 1), "the skipped record must leave a gap, not be renumbered");
    }

    [Test]
    public void EveryRowKeepsItsOriginalAppendIndexSessionAndSegment()
    {
        foreach (CanFrameRow row in _projection.Rows)
        {
            AssembledRecord original = _committed.Records.Single(r => r.AppendIndex == row.AppendIndex);
            Assert.That(original.Kind, Is.EqualTo(RecordKind.RawBytes));
            Assert.That(row.SessionId, Is.EqualTo(SessionId));
            Assert.That(row.SegmentId, Is.EqualTo(original.Timestamp.SegmentId));
            Assert.That(row.Ticks, Is.EqualTo(original.Timestamp.Ticks));
            Assert.That(row.SourceSequence, Is.EqualTo(original.SourceSequence));
            Assert.That(row.PayloadLength, Is.EqualTo(original.RawPayload!.Length));
            Assert.That(_projection.TryGetRowByAppendIndex(row.AppendIndex, out CanFrameRow? found), Is.True);
            Assert.That(found, Is.SameAs(row));
        }

        Assert.That(_projection.TryGetRowByAppendIndex(long.MaxValue, out _), Is.False);
    }

    [Test]
    public void PagingIsBoundedAndReturnsRowsInAppendOrderWithoutDuplicates()
    {
        int total = _projection.Rows.Count;
        Assert.That(total, Is.EqualTo(_projection.Summary.RowCount));

        var seen = new List<long>();
        for (int offset = 0; offset < total; offset += 4)
        {
            CanFramePage page = _projection.Page(offset, 4);
            Assert.That(page.Rows.Count, Is.LessThanOrEqualTo(4));
            Assert.That(page.TotalRows, Is.EqualTo(total));
            seen.AddRange(page.Rows.Select(r => r.AppendIndex));
        }

        Assert.That(seen, Is.Ordered);
        Assert.That(seen.Distinct().Count(), Is.EqualTo(total));
        Assert.That(_projection.Page(total + 10, 4).Rows, Is.Empty);
        Assert.Throws<ArgumentOutOfRangeException>(() => _projection.Page(-1, 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => _projection.Page(0, CanFrameProjection.MaxPageSize + 1));
    }

    [Test]
    public async Task RowCapIsReportedAndCountsStayExact()
    {
        CanFrameProjection capped = await BuildAsync(new CanFrameProjectionOptions { MaxRetainedRows = 3 });

        Assert.That(capped.Rows, Has.Count.EqualTo(3));
        Assert.That(capped.Summary.RowsNotRetained, Is.EqualTo(_projection.Rows.Count - 3));
        Assert.That(capped.Summary.ValidFrameCount, Is.EqualTo(_projection.Summary.ValidFrameCount));
        Assert.That(capped.Summary.EvidenceDigest, Is.EqualTo(_projection.Summary.EvidenceDigest));
    }

    [Test]
    public async Task KeyCapReportsOverflowFramesInsteadOfGrowing()
    {
        CanFrameProjection capped = await BuildAsync(new CanFrameProjectionOptions { MaxKeys = 2 });

        Assert.That(capped.Summary.Keys, Has.Length.EqualTo(2));
        Assert.That(capped.Summary.KeyOverflowFrameCount, Is.GreaterThan(0));
        Assert.That(capped.Summary.ValidFrameCount, Is.EqualTo(_projection.Summary.ValidFrameCount));
    }

    [Test]
    public async Task CanonicalEvidenceDigestIsUnchangedByProjection()
    {
        string replayDigestBefore = await ReplayDigestAsync();
        CanFrameProjection again = await BuildAsync();
        string replayDigestAfter = await ReplayDigestAsync();

        Assert.That(_projection.Summary.EvidenceDigest, Is.EqualTo(replayDigestBefore));
        Assert.That(again.Summary.EvidenceDigest, Is.EqualTo(replayDigestBefore));
        Assert.That(replayDigestAfter, Is.EqualTo(replayDigestBefore));
    }

    [Test]
    public async Task DiagnosticReplayIgnoresRawCanFramesSoObdResultsAreUnchanged()
    {
        await using ICommittedEvidenceReader reader = await _store.OpenTerminalSnapshotAsync(SessionId);
        var report = await DiagnosticSessionReplay.InvestigateSessionAsync(reader);

        Assert.That(report.ObservedRawResponses, Is.Empty);
    }

    [Test]
    public async Task CancellationStopsTheBuild()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await using ICommittedEvidenceReader reader = await _store.OpenTerminalSnapshotAsync(SessionId);
        Assert.ThrowsAsync<OperationCanceledException>(async () => await CanFrameProjection.BuildAsync(reader, options: null, cts.Token));
    }

    [Test]
    public async Task BenchSequenceReplayDecodesWrapFlagsGapRejectsNonMatchingAndPreservesRawDigest()
    {
        const string benchSessionId = "can-bench-seq-01";
        await using var benchSource = new SyntheticBenchSequenceSource();
        RecordingResult recorded = await RecordingCoordinator.RecordAsync(benchSource, _store, RecordingOptions.Default, benchSessionId);
        Assert.That(recorded.FinalizationConfirmed, Is.True, recorded.FailureDetail);

        string rawDigestBefore;
        await using (ICommittedEvidenceReader reader = await _store.OpenTerminalSnapshotAsync(benchSessionId))
        {
            rawDigestBefore = (await DiagnosticSessionReplay.InvestigateSessionAsync(reader)).EvidenceDigest!;
        }

        CanFrameProjection decoded;
        await using (ICommittedEvidenceReader reader = await _store.OpenTerminalSnapshotAsync(benchSessionId))
        {
            decoded = await CanFrameProjection.BuildAsync(reader);
        }

        Assert.That(decoded.Summary.EvidenceDigest, Is.EqualTo(rawDigestBefore));
        Assert.That(decoded.Summary.SequenceSummary, Is.Not.Null);
        Assert.That(decoded.Summary.SequenceSummary!.ContextApplicable, Is.True);
        Assert.That(decoded.Summary.SequenceSummary.DefinitionId, Is.EqualTo(CanSequenceDecoder.DefinitionId));
        Assert.That(decoded.Summary.SequenceSummary.DecodedCount, Is.EqualTo(4));
        Assert.That(decoded.Summary.SequenceSummary.DiscontinuityCount, Is.EqualTo(1));

        Assert.That(decoded.SequenceObservations.Select(o => o.Value).ToArray(), Is.EqualTo(new ushort[] { 65_534, 65_535, 0, 2 }));
        Assert.That(decoded.SequenceObservations[0].HasDiscontinuity, Is.False);
        Assert.That(decoded.SequenceObservations[1].HasDiscontinuity, Is.False);
        Assert.That(decoded.SequenceObservations[2].HasDiscontinuity, Is.False);
        Assert.That(decoded.SequenceObservations[3].HasDiscontinuity, Is.True);
        Assert.That(decoded.SequenceObservations[3].PreviousValue, Is.EqualTo(0));
        Assert.That(decoded.SequenceObservations[3].MissingCountEstimate, Is.EqualTo(1));

        foreach (CanSequenceObservation obs in decoded.SequenceObservations)
        {
            Assert.That(decoded.TryGetRowByAppendIndex(obs.AppendIndex, out CanFrameRow? row), Is.True);
            Assert.That(row!.Key!.Value.CanId, Is.EqualTo(0x100u));
            Assert.That(row.Key.Value.IsExtended, Is.False);
            Assert.That(row.Envelope!.Dlc, Is.EqualTo(8));
        }

        // Non-matching frames (extended 0x100, RTR 0x100, DLC=2 0x100, 0x18DAF110 03 41 0C 7F) must not produce sequence observations.
        CanFrameRow extRow = decoded.Rows.Single(r => r.Key is { IsExtended: true, CanId: 0x100u });
        CanFrameRow rtrRow = decoded.Rows.Single(r => r.Key is { FrameType: CanFrameType.RemoteRequest });
        CanFrameRow shortRow = decoded.Rows.Single(r => r.Key is { IsExtended: false, CanId: 0x100u, FrameType: CanFrameType.Data } && r.Envelope!.Dlc == 2);
        CanFrameRow obdRow = decoded.Rows.Single(r => r.Key is { IsExtended: true, CanId: 0x18DAF110u });
        Assert.That(decoded.TryGetSequenceObservationByAppendIndex(extRow.AppendIndex, out _), Is.False);
        Assert.That(decoded.TryGetSequenceObservationByAppendIndex(rtrRow.AppendIndex, out _), Is.False);
        Assert.That(decoded.TryGetSequenceObservationByAppendIndex(shortRow.AppendIndex, out _), Is.False);
        Assert.That(decoded.TryGetSequenceObservationByAppendIndex(obdRow.AppendIndex, out _), Is.False);

        // Reinterpretation with decoder disabled and with wrong fixture context leaves SQLite raw evidence digest unchanged.
        CanFrameProjection disabled;
        CanFrameProjection wrongContext;
        await using (ICommittedEvidenceReader reader = await _store.OpenTerminalSnapshotAsync(benchSessionId))
        {
            disabled = await CanFrameProjection.BuildAsync(reader, new CanFrameProjectionOptions { EnableBenchSequenceDecoder = false });
        }

        await using (ICommittedEvidenceReader reader = await _store.OpenTerminalSnapshotAsync(benchSessionId))
        {
            wrongContext = await CanFrameProjection.BuildAsync(
                reader,
                new CanFrameProjectionOptions { SequenceContext = new CanSequenceFixtureContext(EvidenceOrigin.Synthetic, "wrong-fixture") });
        }

        string rawDigestAfter;
        await using (ICommittedEvidenceReader reader = await _store.OpenTerminalSnapshotAsync(benchSessionId))
        {
            rawDigestAfter = (await DiagnosticSessionReplay.InvestigateSessionAsync(reader)).EvidenceDigest!;
        }

        Assert.That(disabled.SequenceObservations, Is.Empty);
        Assert.That(disabled.Summary.SequenceSummary!.ContextApplicable, Is.False);
        Assert.That(wrongContext.SequenceObservations, Is.Empty);
        Assert.That(wrongContext.Summary.SequenceSummary!.ContextApplicable, Is.False);
        Assert.That(disabled.Summary.EvidenceDigest, Is.EqualTo(rawDigestBefore));
        Assert.That(wrongContext.Summary.EvidenceDigest, Is.EqualTo(rawDigestBefore));
        Assert.That(rawDigestAfter, Is.EqualTo(rawDigestBefore));
    }

    private sealed class SyntheticBenchSequenceSource : IObservationSource
    {
        private readonly SingleUseSourceGuard _guard = new();

        public SourceDescriptor Descriptor { get; } = new(
            new Provenance(
                EvidenceOrigin.Synthetic,
                AcquisitionMethod.Generator,
                ProvenanceVerification.SyntheticDeclared,
                "ovl.simulation.bench-seq",
                "1.0.0",
                generatorId: "ovl.simulation.bench-seq",
                generatorVersion: "1.0.0",
                scenarioId: "bench-seq-wrap-and-gap",
                scenarioVersion: "1.0",
                scenarioContentHash: null,
                seed: 9UL),
            schemaVersion: "1.0",
            maxPayloadBytes: EvidenceLimits.MaxRawPayloadBytes,
            expectedObservationCount: 8);

        public IAsyncEnumerable<SourceEvent> ReadAsync(CancellationToken cancellationToken = default)
        {
            _guard.ThrowIfDisposed();
            return ReadCoreAsync(cancellationToken);
        }

        public ValueTask DisposeAsync()
        {
            _guard.MarkDisposed();
            return ValueTask.CompletedTask;
        }

        private async IAsyncEnumerable<SourceEvent> ReadCoreAsync([EnumeratorCancellation] CancellationToken ct)
        {
            _guard.AcquireForEnumeration();
            yield return new ClockSegmentAnnouncement(new ClockSegment(1, "ovl.simulation.bench-seq", "device-monotonic", 1_000_000, bootId: "bench-boot-9", resolutionTicks: 1));

            static OwnedBytes Bench(byte b0, byte b1) =>
                new CanRawEnvelopeV1(1, 0x100u, false, false, false, 8, [b0, b1, 0x0B, 0x31, 0x11, 0x22, 0x33, 0x44]).Encode();

            (long Ticks, OwnedBytes Payload)[] frames =
            [
                (0, Bench(0xFE, 0xFF)),
                (10_000, Bench(0xFF, 0xFF)),
                (15_000, new CanRawEnvelopeV1(1, 0x100u, true, false, false, 8, [0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]).Encode()),
                (20_000, Bench(0x00, 0x00)),
                (25_000, new CanRawEnvelopeV1(1, 0x100u, false, true, false, 8, []).Encode()),
                (30_000, new CanRawEnvelopeV1(1, 0x100u, false, false, false, 2, [0x00, 0x00]).Encode()),
                (35_000, new CanRawEnvelopeV1(1, 0x18DAF110u, true, false, false, 4, [0x03, 0x41, 0x0C, 0x7F]).Encode()),
                (40_000, Bench(0x02, 0x00)),
            ];

            long seq = 0;
            foreach ((long ticks, OwnedBytes payload) in frames)
            {
                ct.ThrowIfCancellationRequested();
                seq++;
                yield return new RawObservationEvent(new ClockTimestamp(1, ticks), payload, "can/synthetic/bus1", seq);
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }
    }

    [Test]
    public async Task LaterPartsHoldTheSameRowsAsTheWholeAndCountTheRest()
    {
        CanFrameRow[] all = [.. _projection.Rows];
        Assert.That(all, Has.Length.GreaterThan(5));
        var joined = new List<long>();

        for (int first = 0; first < all.Length; first += 4)
        {
            CanFrameProjection part = await BuildAsync(new CanFrameProjectionOptions { MaxRetainedRows = 4, FirstRetainedRow = first });

            Assert.That(part.FirstRow, Is.EqualTo(first));
            Assert.That(part.Rows.Count + part.Summary.RowsNotRetained, Is.EqualTo(all.Length));
            Assert.That(part.Summary.ValidFrameCount, Is.EqualTo(_projection.Summary.ValidFrameCount));
            Assert.That(part.Summary.EvidenceDigest, Is.EqualTo(_projection.Summary.EvidenceDigest));
            joined.AddRange(part.Rows.Select(r => r.AppendIndex));
        }

        Assert.That(joined, Is.EqualTo(all.Select(r => r.AppendIndex)));
    }

    [Test]
    public async Task SeekingKeepsTheBlockThatHoldsTheRecord()
    {
        CanFrameRow[] all = [.. _projection.Rows];
        for (int i = 0; i < all.Length; i++)
        {
            CanFrameProjection part = await BuildAsync(new CanFrameProjectionOptions { MaxRetainedRows = 4, SeekAppendIndex = all[i].AppendIndex });

            Assert.That(part.FirstRow, Is.EqualTo(i / 4 * 4));
            Assert.That(part.IndexOfAppendIndex(all[i].AppendIndex), Is.EqualTo(i % 4));
        }
    }

    private CanFrameKeySummary KeySummary(bool isExtended, uint id, CanFrameType type) =>
        _projection.Summary.Keys.Single(k => k.Key.IsExtended == isExtended && k.Key.CanId == id && k.Key.FrameType == type);

    private async Task<CanFrameProjection> BuildAsync(CanFrameProjectionOptions? options = null)
    {
        await using ICommittedEvidenceReader reader = await _store.OpenTerminalSnapshotAsync(SessionId);
        return await CanFrameProjection.BuildAsync(reader, options);
    }

    private async Task<string> ReplayDigestAsync()
    {
        await using ICommittedEvidenceReader reader = await _store.OpenTerminalSnapshotAsync(SessionId);
        var report = await DiagnosticSessionReplay.InvestigateSessionAsync(reader);
        return report.EvidenceDigest!;
    }
}
