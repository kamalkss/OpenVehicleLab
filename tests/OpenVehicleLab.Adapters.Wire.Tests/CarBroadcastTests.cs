using System.Diagnostics;
using System.Globalization;
using System.Text;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Dbc;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;
using OpenVehicleLab.TestSupport;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>CAR-27: raw broadcasts and diagnostic replies in one recording. Everything here is invented data.</summary>
[TestFixture]
[NonParallelizable] // asserts on real time
public sealed class CarBroadcastTests
{
    private const string SessionId = "broadcast-test";
    private static readonly RecordingOptions Options = RecordingOptions.ForCarBroadcasts;

    private static ElmConnectionProfile Both =>
        ElmConnectionProfile.CreateCarReader(CarProfile.LexusIs250, CarReaderTarget.BenchPretendCar) with { RecordBroadcasts = true };

    private static ElmApprovedOperation Op(string command) =>
        ElmOperationPolicy.TryGetApprovedByCommand(command, out ElmApprovedOperation? op) ? op! : throw new ArgumentException(command);

    private static CarReaderTransport OpenBench(PretendCarBench bench) =>
        CarReaderTransport.Open(bench.Config, CarReaderTarget.BenchPretendCar, bench.Endpoint, TimeSpan.FromMinutes(30));

    [Test]
    public async Task OnlyOurOwnReaderMayBeAskedForBroadcasts()
    {
        using PretendCarBench bench = new PretendCarBench().Grant(OpenScope.BenchPretendCar);
        await using CarReaderTransport link = OpenBench(bench);
        await link.WriteCommandAsync("OVLB 1\r", CancellationToken.None);
        await link.WriteCommandAsync("OVLB 0\r", CancellationToken.None);
        foreach (string wrong in new[] { "OVLB\r", "OVLB1\r", "OVLB 2\r", "ovlb 1\r", "OVLB 1\r04\r", "OVLB  1\r", "OVLB 1" })
        {
            Assert.ThrowsAsync<InvalidOperationException>(async () => await link.WriteCommandAsync(wrong, CancellationToken.None), wrong);
        }

        foreach (ElmConnectionProfile adapter in new[]
                 {
                     ElmConnectionProfile.CreateBluetoothAdapter(CarProfile.LexusIs250),
                     ElmConnectionProfile.CreateUsbObdAdapter(CarProfile.LexusIs250),
                     ElmConnectionProfile.CreateBleAdapter(CarProfile.LexusIs250),
                     ElmConnectionProfile.CreateSimulator(),
                 })
        {
            Assert.Throws<ArgumentException>(() => _ = new ElmAcquisitionSession(adapter with { RecordBroadcasts = true }));
            Assert.Throws<ArgumentException>(() => _ = new ElmAcquisitionSession(adapter with { ListenOnly = true }));
        }
    }

    [TestCase(1)]
    [TestCase(7)]
    [TestCase(1000)]
    public async Task InterleavedBroadcastsChangeNoReplyAndLoseNoFrame(int chunkSize)
    {
        // Two modules, a "please wait", a long reply, and a broadcast line in every place the firmware can put one.
        const string Codes = "7E8 03 7F 07 78\r|7E9 02 47 00\r|7E8 10 08 47 03 01 71 01 72\r|7E8 21 01 74 00 00 00 00 00\r|\r>|";
        const string Calibration = "7E8 10 13 49 04 01 50 52 45\r|7E8 21 54 45 4E 44 2D 43 41\r|7E8 22 4C 2D 31 00 00 00 00\r|\r>|";
        string Reply(string command) => command switch { "07" => Codes, "0904" => Calibration, _ => FakeReader.Standard(command) };

        await using var plainReader = new FakeReader(c => Reply(c).Replace("|", "", StringComparison.Ordinal), chunkSize);
        (_, List<ElmAcquisitionObservation> plain, IReadOnlyList<SourceEvent> plainEvents) = await RunAsync(plainReader, Both with { RecordBroadcasts = false });

        int sent = 0;
        await using var reader = new FakeReader(null, chunkSize);
        reader.Respond = command => reader.Forwarding
            ? string.Concat(Reply(command).Split('|').SelectMany((part, i) => i == 0 ? [part] : new[] { reader.Frame((uint)(0x100 + (sent++ % 0x600))), part }))
            : Reply(command).Replace("|", "", StringComparison.Ordinal);
        (Exception? failure, List<ElmAcquisitionObservation> seen, IReadOnlyList<SourceEvent> events) = await RunAsync(reader, Both);

        Assert.That(failure, Is.Null);
        Assert.That(sent, Is.GreaterThan(5));
        Assert.That(
            seen.Select(o => (o.Operation.WireCommand, o.AdapterStatus, o.SourceEcu, o.RawTranscript)),
            Is.EqualTo(plain.Select(o => (o.Operation.WireCommand, o.AdapterStatus, o.SourceEcu, o.RawTranscript))));
        Assert.That(
            events.OfType<RawObservationEvent>().Where(e => e.Timestamp.SegmentId == 1).Select(e => Convert.ToHexString(e.Payload.AsSpan())),
            Is.EqualTo(plainEvents.OfType<RawObservationEvent>().Select(e => Convert.ToHexString(e.Payload.AsSpan()))));
        CanRawEnvelopeV1[] frames = [.. Frames(events)];
        Assert.That(frames.Select(f => f.CanId), Is.EqualTo(Enumerable.Range(0, sent).Select(i => (uint)(0x100 + (i % 0x600)))));
        Assert.That(events.OfType<QualityEvent>(), Is.Empty);
    }

    [Test]
    public async Task FramesKeepTheirIdentifierDataAndBoardTime()
    {
        await using var reader = new FakeReader();
        reader.OnForwardingStarted = () => reader.Send(
            "B 5000 S 2C1 8 0011223344556677\rB 5001 E 18DAF110 3 A1B2C3\rB 5001 S 000 0\rB 5004 E 1FFFFFFF 1 FF\r", frames: 4);
        (Exception? failure, _, IReadOnlyList<SourceEvent> events) = await RunAsync(reader, Both);

        RawObservationEvent[] raw = [.. events.OfType<RawObservationEvent>().Where(e => e.Payload.FormatId == CanRawEnvelopeV1.FormatId)];
        ClockSegmentAnnouncement[] clocks = [.. events.OfType<ClockSegmentAnnouncement>()];
        Assert.Multiple(() =>
        {
            Assert.That(failure, Is.Null);
            Assert.That(
                Frames(events).Select(f => (f.CanId, f.IsExtended, f.Dlc, Convert.ToHexString(f.Data.AsSpan()))),
                Is.EqualTo(List((0x2C1u, false, (byte)8, "0011223344556677"), (0x18DAF110u, true, (byte)3, "A1B2C3"), (0u, false, (byte)0, ""), (0x1FFFFFFFu, true, (byte)1, "FF"))));
            Assert.That(raw.Select(e => e.Timestamp.Ticks), Is.EqualTo(List<long>(5000, 5001, 5001, 5004)));
            Assert.That(raw.Select(e => e.Timestamp.SegmentId).Distinct(), Is.EqualTo(List(2)));
            Assert.That(raw.Select(e => e.SourceSequence), Is.EqualTo(List<long?>(1, 2, 3, 4)));
            Assert.That(clocks.Select(c => (c.Segment.SegmentId, c.Segment.ClockKind, c.Segment.TickFrequencyHz)),
                Is.EqualTo(List((1, "host-monotonic", 1_000_000L), (2, "esp32-monotonic", 1000L))));
            Assert.That(clocks[1].Segment.SourceId, Is.Not.EqualTo(clocks[0].Segment.SourceId));
        });
    }

    [TestCase("B 10 S 2C1 8 00112233445566\r")]          // one byte short
    [TestCase("B 10 S 2C1 2 001122\r")]                   // one byte long
    [TestCase("B 10 S 2C1 9 001122334455667788\r")]
    [TestCase("B 10 S 8C1 0\r")]                          // beyond 11 bits
    [TestCase("B 10 E 2C1 0\r")]                          // wrong width
    [TestCase("B 10 E 28DAF110 0\r")]                     // beyond 29 bits
    [TestCase("B 10 S 2C1 1 0G\r")]
    [TestCase("B 10 S 2C1 1\r")]
    [TestCase("B 10 S 2C1 0 \r")]
    [TestCase("B -1 S 2C1 0\r")]
    [TestCase("B  S 2C1 0\r")]
    [TestCase("B 99999999999999999999 S 2C1 0\r")]
    [TestCase("B 10 X 2C1 0\r")]
    [TestCase("B 10 LOST\r")]
    [TestCase("B \r")]
    [TestCase("B 10 S 2C1 8 0011223344556677B 11 S 2C1 8 0011223344556677B 12 S 2C1 8 0011\r")]
    public async Task ADamagedLineIsRecordedAsLossAndNeverAsAFrame(string line)
    {
        await using var reader = new FakeReader();
        reader.OnForwardingStarted = () => reader.Send(line + "B 20 S 123 1 AA\r", frames: 2);
        (Exception? failure, _, IReadOnlyList<SourceEvent> events) = await RunAsync(reader, Both);

        Assert.That(failure, Is.Null);
        Assert.That(Frames(events).Single().CanId, Is.EqualTo(0x123));
        QualityEvent loss = events.OfType<QualityEvent>().Single();
        Assert.That((loss.Kind, loss.Stage, loss.Timestamp.SegmentId), Is.EqualTo((QualityKind.UnknownGap, "car.broadcast.damaged-line", 2)));
        Assert.That(events.Count(e => ReferenceEquals(e, loss) || IsFrame(e)), Is.EqualTo(2));
        Assert.That(events.TakeWhile(e => !ReferenceEquals(e, loss)).Any(IsFrame), Is.False, "The loss is recorded where it happened.");
    }

    [Test]
    public async Task ACutOffBroadcastLineNeverSwallowsThePrompt()
    {
        await using var reader = new FakeReader();
        reader.Respond = c => c == "010C" && reader.Forwarding ? "7E8 04 41 0C 1A F8\r\rB 10 S 12>" : FakeReader.Standard(c);
        (Exception? failure, List<ElmAcquisitionObservation> seen, IReadOnlyList<SourceEvent> events) = await RunAsync(reader, Both);
        Assert.That(failure, Is.Null);
        Assert.That(seen.Count(o => o.Operation.WireCommand == "010C" && o.AdapterStatus == ElmResponseStatus.Ok), Is.EqualTo(2));
        Assert.That(events.OfType<QualityEvent>().Select(q => q.Stage), Does.Contain("car.broadcast.damaged-line"));
        Assert.That(events.Any(IsFrame), Is.False);
    }

    [Test]
    public async Task ABoardClockThatRunsBackwardsIsNotTrusted()
    {
        await using var reader = new FakeReader();
        reader.OnForwardingStarted = () => reader.Send("B 20 S 123 1 AA\rB 19 S 124 1 AA\rB 20 S 125 1 AA\r", frames: 3);
        (_, _, IReadOnlyList<SourceEvent> events) = await RunAsync(reader, Both);
        Assert.That(Frames(events).Select(f => f.CanId), Is.EqualTo(List(0x123u, 0x125u)));
        Assert.That(events.OfType<QualityEvent>().Single().Stage, Is.EqualTo("car.broadcast.damaged-line"));
    }

    [Test]
    public async Task LossesTheReaderReportsAreRecorded()
    {
        await using var reader = new FakeReader();
        reader.OnForwardingStarted = () => reader.Send(
            "B 20 S 123 1 AA\rB 21 LOST 4\rB 22 S 123 1 AA\rB 23 GAP\rB 24 LOST 9\rB 24 LOST 9\r", frames: 2);
        (Exception? failure, _, IReadOnlyList<SourceEvent> events) = await RunAsync(reader, Both);

        Assert.That(failure, Is.Null);
        Assert.That(
            events.OfType<QualityEvent>().Select(q => (q.Kind, q.Stage, q.KnownCount, q.Timestamp.Ticks)),
            Is.EqualTo(new (QualityKind, string, long?, long)[]
            {
                (QualityKind.QueueOverflow, "car.broadcast.reader-lost", 4, 21),
                (QualityKind.UnknownGap, "car.broadcast.controller-restart", null, 23),
                (QualityKind.QueueOverflow, "car.broadcast.reader-lost", 5, 24),
            }));
    }

    [Test]
    public async Task ACountThatDoesNotMatchIsRecordedAsLoss()
    {
        await using var reader = new FakeReader();
        reader.OnForwardingStarted = () => reader.Send("B 20 S 123 1 AA\r", frames: 3);  // Two lines vanished on the way.
        (_, _, IReadOnlyList<SourceEvent> events) = await RunAsync(reader, Both);
        Assert.That(events.OfType<QualityEvent>().Select(q => q.Stage), Is.EqualTo(List("car.broadcast.count-mismatch")));
    }

    [Test]
    public async Task ARecordingThatFallsBehindCountsEveryFrameItDrops()
    {
        const int Total = CarBroadcastLink.MaxQueuedFrames + 5_000;
        await using var reader = new FakeReader();
        reader.OnForwardingStarted = () =>
        {
            for (int i = 0; i < Total; i++)
            {
                reader.Send(string.Create(CultureInfo.InvariantCulture, $"B {i} S 123 1 AA\r"), frames: 1);
            }
        };
        await using var session = new ElmAcquisitionSession(Both);
        await session.ConnectAsync(reader);
        await using ElmObservationSource source = session.CreateRecordingSource([Op("010C")], TimeSpan.Zero, 1, null);
        var events = new List<SourceEvent>();
        bool waited = false;
        await foreach (SourceEvent ev in source.ReadAsync())
        {
            events.Add(ev);
            if (!waited && IsFrame(ev))
            {
                waited = true;
                // The recorder stands still until the reader has delivered everything.
                var wait = Stopwatch.StartNew();
                while (!reader.IsDrained && wait.Elapsed < TimeSpan.FromSeconds(20))
                {
                    await Task.Delay(5);
                }
            }
        }

        long dropped = events.OfType<QualityEvent>().Sum(q => q.KnownCount ?? 0);
        Assert.That(events.OfType<QualityEvent>().Select(q => (q.Kind, q.Stage)).Distinct(),
            Is.EqualTo(List((QualityKind.QueueOverflow, "car.broadcast.app-queue-full"))));
        Assert.That(events.Count(IsFrame) + dropped, Is.EqualTo(Total));
        Assert.That(dropped, Is.GreaterThan(0).And.LessThanOrEqualTo(5_000));
    }

    [Test]
    public async Task OldFirmwareIsRefusedInsteadOfRecordingNoBroadcasts()
    {
        await using var reader = new FakeReader(c => c.StartsWith("OVLB", StringComparison.Ordinal) ? "?\r\r>" : FakeReader.Standard(c));
        (Exception? failure, _, _) = await RunAsync(reader, Both);
        Assert.That(failure, Is.InstanceOf<IOException>().And.Message.Contains("firmware"));
    }

    [Test]
    public async Task BroadcastsLeftOnByACrashedAppDoNotDisturbTheNextConnection()
    {
        await using var reader = new FakeReader();
        reader.Send("55 66 77\r" + string.Concat(Enumerable.Range(0, 2_000).Select(i => $"B {i} S 123 8 0011223344556677\r")) + "B 77 S 12", frames: 0);
        reader.BeforeReset = "3 1 AA\r";
        await using var session = new ElmAcquisitionSession(Both with { RecordBroadcasts = false });
        await session.ConnectAsync(reader);
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Ready));
        Assert.That(reader.Commands, Has.No.Member("OVLB 1"));
    }

    [Test]
    [Category("Slow")]
    public async Task ASessionWithBothKindsReopensInBothReplays()
    {
        using PretendCarBench bench = new PretendCarBench("--active", "--flow", "--codes", "12", "--busy").Grant(OpenScope.BenchPretendCar);
        await using var session = new ElmAcquisitionSession(Both);
        await session.ConnectAsync(OpenBench(bench));
        var seen = new List<ElmAcquisitionObservation>();
        var store = new SqliteSessionStore(bench.Workspace);
        RecordingResult result;
        await using (ElmObservationSource source = session.CreateRecordingSource([Op("010C"), Op("0105")], TimeSpan.Zero, 5, seen.Add))
        {
            result = await RecordingCoordinator.RecordAsync(source, store, Options, SessionId);
        }

        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete), string.Join(",", result.CompletenessReasons) + result.FailureDetail);
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Ready));
        await using ICommittedEvidenceReader forCan = await store.OpenTerminalSnapshotAsync(SessionId);
        CanFrameProjectionSummary can = (await CanFrameProjection.BuildAsync(forCan)).Summary;
        await using ICommittedEvidenceReader forCodes = await store.OpenTerminalSnapshotAsync(SessionId);
        DiagnosticInvestigationReport report = await DiagnosticSessionReplay.InvestigateSessionAsync(forCodes);
        Assert.Multiple(() =>
        {
            // How many frames arrive depends on how long the run takes. That none is missing is checked by "Complete"
            // above: the reader's own total must match.
            Assert.That(can.ValidFrameCount, Is.GreaterThan(100));
            Assert.That((can.InvalidEnvelopeCount, can.UnsupportedFormatCount, can.GapRecordCount), Is.EqualTo((0L, 0L, 0L)));
            Assert.That(can.Keys.Select(k => k.Key.SegmentId).Distinct(), Is.EqualTo(List(2)));
            Assert.That(can.Keys.Any(k => k.Key.CanId == 0x7E8), "A reply is also kept as the frame it arrived in, with the board's time.");
            Assert.That(report.MalformedResponses, Is.Empty);
            Assert.That(report.ObservedRawResponses.Any(r => r.ServiceId == 0x03));
            Assert.That(seen.Count(o => o.Operation.WireCommand == "010C" && o.AdapterStatus == ElmResponseStatus.Ok), Is.EqualTo(5));
        });

        // Ticks never run backwards inside a clock, and each reply value is also in a frame stamped by the board.
        await using ICommittedEvidenceReader records = await store.OpenTerminalSnapshotAsync(SessionId);
        var last = new Dictionary<int, long>();
        var engineFrames = new HashSet<string>();
        await foreach (AssembledRecord record in records.ReadRecordsAsync(CancellationToken.None))
        {
            last.TryGetValue(record.Timestamp.SegmentId, out long before);
            Assert.That(record.Timestamp.Ticks, Is.GreaterThanOrEqualTo(before));
            last[record.Timestamp.SegmentId] = record.Timestamp.Ticks;
            if (record.RawPayload?.FormatId == CanRawEnvelopeV1.FormatId
                && CanRawEnvelopeV1.Decode(record.RawPayload) is { CanId: 0x7E8 } frame)
            {
                engineFrames.Add(Convert.ToHexString(frame.Data.AsSpan()));
            }
        }

        Assert.That(last.Keys, Is.EquivalentTo(List(1, 2)));
        foreach (ElmAcquisitionObservation rpm in seen.Where(o => o.Operation.WireCommand == "010C"))
        {
            string bytes = rpm.RawTranscript.Split('\r').First(l => l.StartsWith("7E8", StringComparison.Ordinal))[4..].Replace(" ", "", StringComparison.Ordinal);
            Assert.That(engineFrames, Does.Contain(bytes));
        }
    }

    [Test]
    [Category("Slow")]
    public async Task ARecordedSessionIsDecodedAndExportedWithoutMixingClocks()
    {
        using PretendCarBench bench = new PretendCarBench("--active", "--flow", "--busy").Grant(OpenScope.BenchPretendCar);
        await using var session = new ElmAcquisitionSession(Both);
        await session.ConnectAsync(OpenBench(bench));
        var seen = new List<ElmAcquisitionObservation>();
        var store = new SqliteSessionStore(bench.Workspace);
        await using (ElmObservationSource source = session.CreateRecordingSource([Op("010C")], TimeSpan.Zero, 5, seen.Add))
        {
            RecordingResult result = await RecordingCoordinator.RecordAsync(source, store, Options, SessionId);
            Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete), result.FailureDetail);
        }

        // The engine's reply frame "04 41 0C hh ll" is also a broadcast record, so the same value must come out of both paths.
        DbcDatabase definitions = DbcParser.Parse(
            "BO_ 2024 ENGINE_REPLY: 8 XXX\n SG_ RPM : 31|16@0+ (0.25,0) [0|16383.75] \"rpm\" XXX\n"u8, "invented.dbc").Database!;
        var samples = new List<DecodedBroadcastSample>();
        await using (ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(SessionId))
        {
            await foreach (DecodedBroadcastSample sample in DbcBroadcastDecoder.DecodeAsync(reader, definitions))
            {
                samples.Add(sample);
            }
        }

        HashSet<string> fromFrames = [.. samples.Select(s => ((int)s.RawInteger!.Value).ToString("X4", CultureInfo.InvariantCulture))];
        HashSet<string> fromReplies = [.. seen.Where(o => o.Operation.WireCommand == "010C")
            .Select(o => o.RawTranscript.Split('\r').First(l => l.StartsWith("7E8", StringComparison.Ordinal)).Replace(" ", "", StringComparison.Ordinal).Substring(9, 4))];
        Assert.That(fromReplies, Is.Not.Empty);
        Assert.That(fromReplies, Is.SubsetOf(fromFrames));
        Assert.That(samples.Select(s => s.ClockSegmentId).Distinct(), Is.EqualTo(List(2)));

        await using ICommittedEvidenceReader forCount = await store.OpenTerminalSnapshotAsync(SessionId);
        CanFrameProjection frames = await CanFrameProjection.BuildAsync(forCount);
        await using ICommittedEvidenceReader forExport = await store.OpenTerminalSnapshotAsync(SessionId);
        SavvyCanExportResult export = await SavvyCanCsvExporter.ExportAsync(forExport, Path.Combine(bench.Workspace, "can-csv"));
        string[] rows = File.ReadAllLines(Path.Combine(export.OutputDirectory, export.Files.Single().FileName))[1..];
        Assert.That(rows, Has.Length.EqualTo(frames.Summary.ValidFrameCount));
        Assert.That(export.Files[0].ClockSegmentId, Is.EqualTo(2));
        for (int i = 0; i < rows.Length; i++)
        {
            CanFrameRow frame = frames.Rows[i];
            string[] cells = rows[i].Split(',');
            string expected = string.Join(",", frame.Envelope!.Data.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
            if (cells.Length != 14 || long.Parse(cells[0], CultureInfo.InvariantCulture) != frame.Ticks * 1000 || cells[3] != "Rx"
                || uint.Parse(cells[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture) != frame.Envelope.CanId
                || string.Join(",", cells[6..]).TrimEnd(',') != expected)
            {
                Assert.Fail($"Row {i}: {rows[i]}");
            }
        }
    }

    [Test]
    public async Task ListeningWorksWithTheTransmitterOff()
    {
        using PretendCarBench bench = new PretendCarBench("--disarmed").Grant(OpenScope.BenchPretendCar);  // Firmware built to listen only.
        await using var session = new ElmAcquisitionSession(ElmConnectionProfile.CreateCarListener(CarProfile.LexusIs250, CarReaderTarget.BenchPretendCar));
        await session.ConnectAsync(OpenBench(bench));
        Assert.Throws<InvalidOperationException>(() => session.CreateRecordingSource([Op("010C")], TimeSpan.Zero, 1, null));
        var store = new SqliteSessionStore(bench.Workspace);
        RecordingResult result;
        await using (ElmObservationSource source = session.CreateListeningSource(TimeSpan.FromSeconds(1.5)))
        {
            result = await RecordingCoordinator.RecordAsync(source, store, Options, SessionId);
        }

        await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(SessionId);
        CanFrameProjectionSummary can = (await CanFrameProjection.BuildAsync(reader)).Summary;
        Assert.Multiple(() =>
        {
            Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete), string.Join(",", result.CompletenessReasons) + result.FailureDetail);
            Assert.That(can.ValidFrameCount, Is.GreaterThan(10), "The pretend car sends about 100 frames a second.");
            Assert.That(can.Keys.Any(k => k.Key.CanId is >= 0x7DF and <= 0x7EF), Is.False, "Nothing was asked, so nothing answered.");
        });
    }

    [Test]
    [Category("Slow")]
    public async Task AReaderThatStopsWhileListeningEndsTheRecordingAsIncomplete()
    {
        await using var reader = new FakeReader();
        reader.OnForwardingStarted = () =>
        {
            reader.Send("B 20 S 123 1 AA\rB 21 LOST 4\rB 21 END 1\r", frames: 1);
            reader.Faulted = true;
        };
        await using var session = new ElmAcquisitionSession(ElmConnectionProfile.CreateCarListener(CarProfile.LexusIs250, CarReaderTarget.BenchPretendCar));
        await session.ConnectAsync(reader);
        await using ElmObservationSource source = session.CreateListeningSource(TimeSpan.FromMinutes(5));
        (RecordingResult result, IReadOnlyList<AssembledRecord> records) = await SaveAsync(source);
        Assert.Multiple(() =>
        {
            Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
            Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
            Assert.That(result.FailureDetail, Does.Contain("too busy"));
            Assert.That(result.KnownLostCount, Is.EqualTo(4));
            Assert.That(records.Count(r => r.Kind == RecordKind.RawBytes), Is.EqualTo(1));
        });
    }

    [Test]
    [Category("Slow")]
    public async Task APulledCableKeepsWhatArrivedAndIsNeverComplete()
    {
        using PretendCarBench bench = new PretendCarBench("--active", "--flow", "--busy").Grant(OpenScope.BenchPretendCar);
        await using var session = new ElmAcquisitionSession(Both);
        await session.ConnectAsync(OpenBench(bench));
        int answers = 0;
        await using ElmObservationSource source = session.CreateRecordingSource([Op("010C")], TimeSpan.Zero, 10_000, o =>
        {
            // Well after broadcasts began, which is right after the first answer.
            if (o.Operation.WireCommand == "010C" && ++answers == 20)
            {
                bench.StopBoard();
            }
        });
        var store = new SqliteSessionStore(bench.Workspace);
        RecordingResult result = await RecordingCoordinator.RecordAsync(source, store, Options, SessionId);
        await using ICommittedEvidenceReader kept = await store.OpenTerminalSnapshotAsync(SessionId);
        Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(result.HasUnknownLoss, Is.True);
        Assert.That((await CanFrameProjection.BuildAsync(kept)).Summary.ValidFrameCount, Is.GreaterThan(0));
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Faulted));
    }

    [Test]
    public async Task StoppingARecordingSwitchesBroadcastsOffAgain()
    {
        await using var reader = new FakeReader();
        await using var session = new ElmAcquisitionSession(Both);
        await session.ConnectAsync(reader);
        using var stop = new CancellationTokenSource();
        await using (ElmObservationSource source = session.CreateRecordingSource([Op("010C")], TimeSpan.FromMilliseconds(5), 100_000, o =>
                     {
                         if (o.Operation.WireCommand == "010C")
                         {
                             stop.Cancel();
                         }
                     }, stop.Token))
        {
            using var workspace = new Folder();
            RecordingResult result = await RecordingCoordinator.RecordAsync(source, new SqliteSessionStore(workspace.Path), Options, SessionId, stop.Token);
            Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        }

        Assert.That(reader.Forwarding, Is.False);
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Ready));

        // The same connection can record again.
        reader.OnForwardingStarted = () => reader.Send(reader.Frame(0x321), frames: 0);
        await using ElmObservationSource again = session.CreateRecordingSource([Op("010C")], TimeSpan.Zero, 1, null);
        var events = new List<SourceEvent>();
        await foreach (SourceEvent ev in again.ReadAsync())
        {
            events.Add(ev);
        }

        Assert.That(Frames(events).Select(f => f.CanId), Is.EqualTo(List(0x321u)));
        Assert.That(events.OfType<QualityEvent>(), Is.Empty);
    }

    [Test]
    public async Task ARecordingEndsAtItsFrameLimitWithoutLosingAnything()
    {
        await using var reader = new FakeReader();
        reader.OnForwardingStarted = () =>
        {
            for (int i = 0; i < 300; i++)
            {
                reader.Send(reader.Frame(0x123), frames: 0);
            }
        };
        (Exception? failure, _, IReadOnlyList<SourceEvent> events) = await RunAsync(
            reader, Both with { MaxBroadcastFrames = 100 }, cycles: 1_000_000);
        Assert.That(failure, Is.Null);
        Assert.That(events.Count(IsFrame), Is.EqualTo(300));
        Assert.That(events.OfType<QualityEvent>(), Is.Empty);
    }

    /// <summary>
    /// Sizing for a full 500 kbit/s bus: about 3,800 frames a second, with about 10 questions a second alongside,
    /// through the splitter, the recorder and SQLite. The reader and the bus are simulated on the PC: this measures the
    /// app, not the USB link or the board.
    /// Measured 2026-12-21 on the development PC: 3,800/s for 5 s stored completely, with at most 113 frames waiting;
    /// 10,000/s and 20,000/s also stored completely; at 40,000/s it stored 18,000 to 25,000/s and counted the rest as lost.
    /// </summary>
    [TestCase(3_800, Category = "Slow")]
    [TestCase(10_000, Explicit = true, Reason = "Looks for the ceiling of one PC. Run by hand.", Category = "Slow")]
    [TestCase(20_000, Explicit = true, Reason = "Looks for the ceiling of one PC. Run by hand.", Category = "Slow")]
    [TestCase(40_000, Explicit = true, Reason = "Looks for the ceiling of one PC. Run by hand.", Category = "Slow")]
    [Category("Slow")]
    public async Task KeepsUpWithAFullBusWhileAskingQuestions(int rate)
    {
        await using var reader = new FakeReader();
        await using var session = new ElmAcquisitionSession(Both);
        await session.ConnectAsync(reader);
        int produced = 0;
        double producedFor = 0;
        Task? bus = null;
        reader.OnForwardingStarted = () => bus = Task.Run(async () =>
        {
            var clock = Stopwatch.StartNew();
            while (reader.Forwarding)
            {
                int due = (int)(clock.Elapsed.TotalSeconds * rate);
                var text = new StringBuilder();
                for (; produced < due; produced++)
                {
                    text.Append(reader.Line((uint)(produced % 0x700)));
                }

                reader.SendWhileForwarding(text.ToString(), produced);
                await Task.Delay(5);
            }

            producedFor = clock.Elapsed.TotalSeconds;
        });

        int asked = 0;
        await using ElmObservationSource source = session.CreateRecordingSource(
            [Op("010C")], TimeSpan.FromMilliseconds(90), 56, o => asked += o.Operation.WireCommand == "010C" ? 1 : 0);
        using var workspace = new Folder();
        var store = new SqliteSessionStore(workspace.Path);
        var watch = Stopwatch.StartNew();
        RecordingResult result = await RecordingCoordinator.RecordAsync(source, store, Options, SessionId);
        watch.Stop();
        await bus!;

        await using ICommittedEvidenceReader snapshot = await store.OpenTerminalSnapshotAsync(SessionId);
        CanFrameProjectionSummary can = (await CanFrameProjection.BuildAsync(snapshot)).Summary;
        long size = new DirectoryInfo(workspace.Path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        TestContext.Out.WriteLine(
            $"frames={can.ValidFrameCount} asked={asked} bus={producedFor:F2}s recorded={watch.Elapsed.TotalSeconds:F2}s " +
            $"peak-queue={session.PeakQueuedBroadcasts} bytes-per-record={size / (double)can.RecordCount:F0}");
        Assert.Multiple(() =>
        {
            Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete), string.Join(",", result.CompletenessReasons) + result.FailureDetail);
            Assert.That(can.ValidFrameCount + result.KnownLostCount, Is.EqualTo(reader.FramesSent), "Every frame is stored or counted as lost.");
            Assert.That(can.ValidFrameCount, Is.EqualTo(reader.FramesSent));
            Assert.That(can.ValidFrameCount / producedFor, Is.GreaterThan(rate * 0.95), "The simulated bus itself was too slow.");
            Assert.That(can.GapRecordCount, Is.Zero);
            Assert.That(asked, Is.EqualTo(56));
            Assert.That(session.PeakQueuedBroadcasts, Is.LessThan(CarBroadcastLink.MaxQueuedFrames / 2));
        });
    }

    private static T[] List<T>(params T[] items) => items;

    private static bool IsFrame(SourceEvent ev) => ev is RawObservationEvent { Payload.FormatId: CanRawEnvelopeV1.FormatId };

    private static IEnumerable<CanRawEnvelopeV1> Frames(IEnumerable<SourceEvent> events) =>
        events.Where(IsFrame).Select(e => CanRawEnvelopeV1.Decode(((RawObservationEvent)e).Payload));

    private static async Task<(Exception? Failure, List<ElmAcquisitionObservation> Seen, IReadOnlyList<SourceEvent> Events)> RunAsync(
        FakeReader reader, ElmConnectionProfile profile, int cycles = 2)
    {
        var seen = new List<ElmAcquisitionObservation>();
        var events = new List<SourceEvent>();
        await using var session = new ElmAcquisitionSession(profile);
        await session.ConnectAsync(reader);
        await using ElmObservationSource source = session.CreateRecordingSource([Op("010C")], TimeSpan.Zero, cycles, seen.Add);
        try
        {
            await foreach (SourceEvent ev in source.ReadAsync())
            {
                events.Add(ev);
            }
        }
        catch (IOException ex)
        {
            return (ex, seen, events);
        }

        return (null, seen, events);
    }

    private static async Task<(RecordingResult Result, IReadOnlyList<AssembledRecord> Records)> SaveAsync(ElmObservationSource source)
    {
        using var workspace = new Folder();
        var store = new SqliteSessionStore(workspace.Path);
        RecordingResult result = await RecordingCoordinator.RecordAsync(source, store, Options, SessionId);
        return (result, (await store.ReadCommittedSessionAsync(SessionId)).Records);
    }

    private sealed class Folder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ovl-broadcast-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }

    /// <summary>A pretend board at text level, so a test decides exactly which characters arrive and when.</summary>
    private sealed class FakeReader(Func<string, string>? respond = null, int chunkSize = 1024) : IElmTextTransport
    {
        private readonly object _gate = new();
        private readonly Queue<string> _chunks = new();
        private readonly SemaphoreSlim _ready = new(0);
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private long _lastMs;

        public Func<string, string>? Respond { get; set; } = respond;
        public Action? OnForwardingStarted { get; set; }
        public string BeforeReset { get; set; } = "";
        public bool Forwarding { get; private set; }
        public bool Faulted { get; set; }
        public long FramesSent { get; private set; }
        public List<string> Commands { get; } = [];
        public bool IsDrained => _ready.CurrentCount == 0;

        public static string Standard(string command) => command switch
        {
            "ATZ" => $"OVL-CAR-READER 1 TABLE {CarReadTable.Checksum:X8} ACTIVE 1 FLOW 1\r\r>",
            "ATDPN" => "6\r\r>",
            "0100" => "7E8 06 41 00 00 10 00 00\r\r>",
            "010C" => "7E8 04 41 0C 1A F8\r\r>",
            "03" or "07" or "0A" => $"7E8 02 {0x40 + Convert.ToInt32(command, 16):X2} 00\r\r>",
            _ when command[0] is 'A' or 'O' => "OK\r\r>",
            _ => "NO DATA\r\r>",
        };

        /// <summary>One frame line stamped now, counted as sent.</summary>
        public string Frame(uint id)
        {
            FramesSent++;
            return Line(id);
        }

        /// <summary>Sends lines unless broadcasts were switched off meanwhile.</summary>
        public void SendWhileForwarding(string text, long totalSent)
        {
            lock (_gate)
            {
                if (Forwarding)
                {
                    FramesSent = totalSent;
                    Send(text, frames: 0);
                }
            }
        }

        public string Line(uint id)
        {
            lock (_gate)
            {
                _lastMs = Math.Max(_lastMs, _clock.ElapsedMilliseconds);
                return string.Create(CultureInfo.InvariantCulture, $"B {_lastMs} S {id:X3} 8 0011223344556677\r");
            }
        }

        public void Send(string text, int frames)
        {
            lock (_gate)
            {
                FramesSent += frames;
                foreach (string line in frames > 0 ? text.Split('\r') : [])
                {
                    _lastMs = line.Split(' ') is ["B", var ms, ..] && long.TryParse(ms, out long at) ? Math.Max(_lastMs, at) : _lastMs;
                }

                for (int i = 0; i < text.Length; i += chunkSize)
                {
                    _chunks.Enqueue(text.Substring(i, Math.Min(chunkSize, text.Length - i)));
                    _ready.Release();
                }
            }
        }

        public ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken)
        {
            string command = commandWithTerminator.TrimEnd('\r');
            Commands.Add(command);
            string reply = (Respond ?? Standard)(command);
            lock (_gate)
            {
                if (command == "OVLB 0" && Forwarding && !Faulted)
                {
                    Forwarding = false;
                    reply = $"B {Math.Max(_lastMs, _clock.ElapsedMilliseconds)} END {FramesSent}\r" + reply;
                }

                if (Faulted)
                {
                    reply = command == "OVLS" ? "STATE FAULT FAULT FRAMES-LOST ARM 1 FRAMES 9 LOST 4\r\r>" : "CAN ERROR\r\r>";
                }

                Send(command == "ATZ" ? BeforeReset + reply : reply, frames: 0);
                if (command == "OVLB 1" && !reply.StartsWith('?'))
                {
                    Forwarding = true;
                    FramesSent = 0;
                    OnForwardingStarted?.Invoke();
                }
            }

            return ValueTask.CompletedTask;
        }

        public async ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken)
        {
            await _ready.WaitAsync(cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                return _chunks.Dequeue();
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
