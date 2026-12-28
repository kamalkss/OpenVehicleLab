using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Mcp;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>The derived values, baseline comparison, CAN counts and bookmarks an AI client may read.</summary>
[TestFixture]
public sealed class McpNewToolTests
{
    private static readonly int[] BothRecords = [0, 1];
    private const string Vin = "1HGCM82633A004352"; // Invented.
    private const string Scenario = "car-lexus-is250-2011";
    private static readonly string[] ComparisonFields = ["signal", "module", "regime", "assessment", "currentMedian", "p5", "p95", "unit"];
    private static readonly string[] ThreeAndNow = ["a", "b", "c", "now"];
    private static readonly string[] TwoAndNow = ["a", "b", "now"];
    private static readonly string[] CandidateFields =
        ["canId", "byteOffset", "bitLength", "endianness", "signed", "referenceSignal", "rSquared", "estimatedScale", "estimatedOffset", "pairedSamples", "status"];
    private string _workspace = null!;

    [SetUp]
    public void SetUp()
    {
        _workspace = Path.Combine(Path.GetTempPath(), "ovl-mcp-new-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workspace);
    }

    [TearDown]
    public void TearDown()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_workspace, recursive: true);
    }

    [Test]
    public async Task TheCanSummaryCountsFramesAndNeverGivesTheirBytes()
    {
        await RecordingCoordinator.RecordAsync(new CanSource(2), Store(), sessionId: "can");

        string text = Text(await Call("read_can_summary", "can"));
        JsonObject answer = JsonNode.Parse(text)!.AsObject();

        JsonObject first = answer["canIds"]![0]!.AsObject();
        byte[] vin = Encoding.ASCII.GetBytes(Vin);
        Assert.Multiple(() =>
        {
            Assert.That((long)answer["totalFrames"]!, Is.EqualTo(12), "six for each of two ids");
            Assert.That((int)answer["clockSegments"]!, Is.EqualTo(1));
            Assert.That((long)answer["lossEvents"]!, Is.EqualTo(1));
            Assert.That((string)first["canIdHex"]!, Is.EqualTo("0x7E8"));
            Assert.That((long)first["frameCount"]!, Is.EqualTo(6));
            Assert.That((double)first["approxHz"]!, Is.EqualTo(100));
            Assert.That((int)first["minDlc"]!, Is.EqualTo(1));
            Assert.That((int)first["maxDlc"]!, Is.EqualTo(8));
            Assert.That((string)answer["privacy"]!, Does.Contain("withheld"));
            Assert.That(text, Does.Not.Contain(Vin).And.Not.Contain(Vin[..8]));
            Assert.That(text.Replace(" ", string.Empty, StringComparison.Ordinal), Does.Not.Contain(Convert.ToHexString(vin, 0, 4)).IgnoreCase);
        });
    }

    [Test]
    [Category("Slow")]
    public async Task ABaselineComparisonUsesTheNamedRecordingsAndAlwaysSaysWhatItCannotSee()
    {
        foreach (string id in ThreeAndNow)
        {
            await RecordCar(id, ElmSourceProvenance.LiveAdapter);
        }

        JsonObject answer = Answer(await Compare("now", "a", "b", "c"));

        Assert.Multiple(() =>
        {
            Assert.That((string)answer["status"]!, Is.EqualTo(nameof(BaselineStatus.Ready)));
            Assert.That((string)answer["disclosure"]!, Is.EqualTo(BaselineComparator.ChronicFaultDisclosure));
            Assert.That(answer["excluded"]!.AsArray(), Is.Empty);
            Assert.That(answer["signals"]!.AsArray(), Is.Not.Empty);
            Assert.That(answer["signals"]![0]!.AsObject().Select(static p => p.Key),
                Is.SupersetOf(ComparisonFields));
        });
    }

    [Test]
    public async Task InventedAndRealRecordingsAreNotCompared()
    {
        foreach (string id in TwoAndNow)
        {
            await RecordCar(id, ElmSourceProvenance.LiveAdapter);
        }

        await RecordCar("invented", ElmSourceProvenance.Simulator);

        JsonObject answer = Answer(await Compare("now", "a", "b", "invented"));

        Assert.That((string)answer["status"]!, Is.EqualTo(nameof(BaselineStatus.OriginMismatch)));
        Assert.That(answer["signals"]!.AsArray(), Is.Empty);
        Assert.That((string)answer["disclosure"]!, Is.EqualTo(BaselineComparator.ChronicFaultDisclosure));
    }

    [TestCase("a,b")]
    [TestCase("a,b,a")]
    [TestCase("a,b,A")]
    [TestCase("a,b,now")]
    [TestCase("a,b,..\\..\\secret")]
    [TestCase("a,b,c:/x")]
    public async Task AWrongListOfRecordingsIsRefusedWithoutReadingAny(string ids)
    {
        JsonObject reply = await Compare("now", ids.Split(','));

        Assert.That((bool)reply["result"]!["isError"]!, Is.True);
        Assert.That(Text(reply), Does.Contain(BaselineComparator.ChronicFaultDisclosure).And.Not.Contain("secret"));
    }

    [Test]
    public async Task TheListOfRecordingsIsAnArrayInTheSchema()
    {
        JsonObject reply = await Send("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");

        JsonObject compare = reply["result"]!["tools"]!.AsArray().Single(static t => (string)t!["name"]! == "compare_to_baseline")!.AsObject();
        JsonNode list = compare["inputSchema"]!["properties"]!["baselineSessionIds"]!;
        Assert.That((string)list["type"]!, Is.EqualTo("array"));
        Assert.That((string)list["items"]!["type"]!, Is.EqualTo("string"));
    }

    [Test]
    [Category("Slow")]
    public async Task DerivedValuesComeWithHowTheyWereMade()
    {
        await RecordCar("volts", ElmSourceProvenance.Simulator, adapterVoltage: "12.1 V");

        JsonObject answer = Answer(await Call("read_derived_signals", "volts"));

        JsonObject drop = answer["signals"]!.AsArray().Select(static s => s!.AsObject())
            .First(static s => (string)s["signalId"]! == DerivedSignalCatalog.SupplyVoltageDrop && (string)s["status"]! == "calculated");
        Assert.Multiple(() =>
        {
            Assert.That((string)drop["value"]!, Is.EqualTo("0.1"));
            Assert.That((string)drop["unit"]!, Is.EqualTo("V"));
            Assert.That((string)drop["displayName"]!, Is.Not.Empty);
            Assert.That((string)drop["module"]!, Is.EqualTo("7E8"));
            Assert.That((string)drop["inputSummary"]!, Does.Contain("reading"));
        });
    }

    [Test]
    public async Task BookmarksComeWithTheReadingsAroundThem()
    {
        await RecordCar("marked", ElmSourceProvenance.Simulator, mark: "note from " + Vin);

        string text = Text(await Call("read_bookmarks", "marked"));
        JsonObject mark = JsonNode.Parse(text)!["bookmarks"]![0]!.AsObject();

        Assert.Multiple(() =>
        {
            Assert.That((string)mark["tag"]!, Is.EqualTo("Noise or vibration"));
            Assert.That((string)mark["kind"]!, Is.EqualTo(nameof(EventBookmarkKind.NoiseOrVibration)));
            Assert.That((double)mark["timeSeconds"]!, Is.GreaterThanOrEqualTo(0));
            Assert.That(mark["readings"]!.AsArray(), Is.Not.Empty);
            Assert.That(text, Does.Not.Contain(Vin));
        });
    }

    [Test]
    [Category("Slow")]
    public async Task ALongAnswerIsCutAndSaysWhereToGoOn()
    {
        await RecordingCoordinator.RecordAsync(new CanSource(1500), Store(), sessionId: "busy");

        JsonObject reply = await Call("read_can_summary", "busy");
        JsonObject answer = Answer(reply);

        Assert.Multiple(() =>
        {
            Assert.That(Encoding.UTF8.GetByteCount(reply.ToJsonString()), Is.LessThanOrEqualTo(64 * 1024));
            Assert.That((bool)answer["truncated"]!, Is.True);
            Assert.That((int)answer["notShown"]!, Is.GreaterThan(0));
            Assert.That((int)answer["nextStartAt"]!, Is.EqualTo(answer["canIds"]!.AsArray().Count));
        });
    }

    [Test]
    public async Task FreezeFramesWithSeveralRecordsComeWithTheChangeBetweenThem()
    {
        await RecordingCoordinator.RecordAsync(new TwoStoredFramesSource(), Store(), sessionId: "frames");

        JsonObject reply = await Call("read_freeze_frames", "frames");
        JsonObject timeline = Answer(reply)["timelines"]!.AsArray().Single()!.AsObject();
        JsonObject speed = timeline["signals"]!.AsArray().Single()!.AsObject();

        Assert.Multiple(() =>
        {
            Assert.That(Encoding.UTF8.GetByteCount(reply.ToJsonString()), Is.LessThanOrEqualTo(64 * 1024));
            Assert.That((string)timeline["module"]!, Is.EqualTo("7E8"));
            Assert.That((string)timeline["code"]!, Is.EqualTo("P0301"));
            Assert.That(timeline["records"]!.AsArray().Select(static r => (int)r!), Is.EqualTo(BothRecords));
            Assert.That((decimal)speed["values"]!["1"]!, Is.EqualTo(1600m));
            Assert.That((decimal)speed["delta"]!, Is.EqualTo(800m));
            Assert.That((bool)speed["changed"]!, Is.True);
        });
    }

    [Test]
    public async Task SignalCandidatesAreOnlyNumbersAboutAPlaceAndNeverFrameBytes()
    {
        await RecordingCoordinator.RecordAsync(new DriveSource(), Store(), sessionId: "drive");

        JsonObject reply = await Call("find_can_signal_candidates", "drive");
        JsonObject answer = Answer(reply);
        JsonObject best = answer["candidates"]![0]!.AsObject();

        Assert.Multiple(() =>
        {
            Assert.That(Encoding.UTF8.GetByteCount(reply.ToJsonString()), Is.LessThanOrEqualTo(64 * 1024));
            Assert.That(best.Select(static p => p.Key), Is.EqualTo(CandidateFields));
            Assert.That(((string)best["canId"]!, (int)best["byteOffset"]!, (int)best["bitLength"]!), Is.EqualTo(("0x1A0", 0, 16)));
            Assert.That(((string)best["endianness"]!, (string)best["referenceSignal"]!, (string)best["estimatedScale"]!),
                Is.EqualTo(("big", "obd.engine_speed", "0.25")));
            Assert.That((string)best["status"]!, Is.EqualTo("candidate_unverified"));
            Assert.That(Text(reply), Does.Not.Contain("DEADBEEF").IgnoreCase.And.Not.Contain(_workspace));
        });
    }

    [TestCase("find_can_signal_candidates")]
    [TestCase("read_derived_signals")]
    [TestCase("read_can_summary")]
    [TestCase("read_bookmarks")]
    [TestCase("compare_to_baseline")]
    public async Task AHugeRequestIdIsRefused(string tool)
    {
        JsonObject reply = await Send(
            "{\"jsonrpc\":\"2.0\",\"id\":\"" + new string('x', 2000) + "\",\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\"}}");

        Assert.That((int)reply["error"]!["code"]!, Is.EqualTo(-32600));
    }

    private SqliteSessionStore Store() => new(_workspace);

    private async Task RecordCar(string sessionId, ElmSourceProvenance provenance, string? adapterVoltage = null, string? mark = null)
    {
        CarProfile car = CarProfile.All.Single(static c => c.Id == "lexus-is250-2011");
        var profile = ElmConnectionProfile.CreateBluetoothAdapter(car) with
        {
            AdapterVoltageInterval = TimeSpan.Zero,
            UseMultiPidRequests = false,
        };
        await using var session = adapterVoltage is null
            ? new ElmAcquisitionSession(provenance, scenarioId: Scenario)
            : new ElmAcquisitionSession(profile);
        await using var transport = new ScriptedElmTransport(
            (cmd, _) => cmd switch
            {
                "ATRV" => adapterVoltage + "\r>",
                "ATDPN" => "6\r>",
                "0100" => "7E8 06 41 00 18 18 00 01\r>",
                "0120" => "7E8 06 41 20 00 00 00 01\r>",
                "0140" => "7E8 06 41 40 40 00 00 00\r>",
                "0105" => "7E8 03 41 05 82\r>",
                "010C" => "7E8 04 41 0C 0C 80\r>",
                "010D" => "7E8 03 41 0D 00\r>",
                "0142" => "7E8 04 41 42 2E E0\r>",
                _ => cmd.StartsWith("AT", StringComparison.Ordinal) ? "OK\r>" : "NO DATA\r>",
            },
            chunkSize: 1000);
        await session.ConnectAsync(transport);
        ElmObservationSource? source = null;
        bool marked = false;
        source = session.CreateRecordingSource(
            [.. ElmOperationPolicy.PolledMeasurementOperations.Where(static o => o.WireCommand is "0105" or "010C" or "010D" or "0142")],
            TimeSpan.Zero, maxCycles: 20,
            _ => marked |= mark is not null && !marked && source!.MarkEvent(EventBookmarkKind.NoiseOrVibration, mark));
        await using (source)
        {
            await RecordingCoordinator.RecordAsync(source, Store(), sessionId: sessionId);
        }
    }

    private Task<JsonObject> Compare(string sessionId, params string[] baseline) => Call(
        "compare_to_baseline", sessionId, new JsonObject { ["baselineSessionIds"] = new JsonArray([.. baseline.Select(static b => (JsonNode)b)]) });

    private Task<JsonObject> Call(string tool, string sessionId, JsonObject? more = null)
    {
        var arguments = new JsonObject { ["sessionId"] = sessionId };
        foreach ((string name, JsonNode? value) in more ?? [])
        {
            arguments[name] = value?.DeepClone();
        }

        return Send(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = arguments },
        }.ToJsonString());
    }

    private async Task<JsonObject> Send(string line) =>
        (await new McpServer(new SessionReader(_workspace)).HandleAsync(line, CancellationToken.None))!;

    private static string Text(JsonObject reply) => (string)reply["result"]!["content"]![0]!["text"]!;

    private static JsonObject Answer(JsonObject reply)
    {
        Assert.That((bool)reply["result"]!["isError"]!, Is.False, Text(reply));
        return JsonNode.Parse(Text(reply))!.AsObject();
    }

    /// <summary>A broadcast that carries the invented engine speed in its first two bytes, with standard replies beside it.</summary>
    private sealed class TwoStoredFramesSource : IObservationSource
    {
        public SourceDescriptor Descriptor { get; } = new CanSource(1).Descriptor;

        public async IAsyncEnumerable<SourceEvent> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ClockSegmentAnnouncement(new ClockSegment(1, "ovl.test.can", "device-monotonic", 1_000_000));
            (byte Parameter, byte Frame, byte[] Reply)[] replies =
            [
                (0x02, 0, [0x42, 0x02, 0x00, 0x03, 0x01]), (0x0C, 0, [0x42, 0x0C, 0x00, 0x0C, 0x80]),
                (0x02, 1, [0x42, 0x02, 0x01, 0x03, 0x01]), (0x0C, 1, [0x42, 0x0C, 0x01, 0x19, 0x00]),
            ];
            long sequence = 0;
            foreach ((byte parameter, byte frame, byte[] reply) in replies)
            {
                yield return new RawObservationEvent(new ClockTimestamp(1, sequence * 1000),
                    new ObdRawEnvelopeV1(ObdRawPayloadKind.CompleteApplicationPayload, ProvenanceVerification.SyntheticDeclared, "7E8", 0x02,
                        parameter, frame, "test", [.. reply]).Encode(), "obd/raw/test", ++sequence);
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class DriveSource : IObservationSource
    {
        public SourceDescriptor Descriptor { get; } = new CanSource(1).Descriptor;

        public async IAsyncEnumerable<SourceEvent> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ClockSegmentAnnouncement(new ClockSegment(1, "ovl.test.can", "device-monotonic", 1_000_000));
            long sequence = 0;
            for (int frame = 0; frame < 60; frame++)
            {
                int raw = 3200 + (frame * 548 % 12000);
                byte[] data = [(byte)(raw >> 8), (byte)raw, 0xDE, 0xAD, 0xBE, 0xEF];
                yield return new RawObservationEvent(new ClockTimestamp(1, frame * 100_000L),
                    new CanRawEnvelopeV1(1, 0x1A0, false, false, false, 6, ImmutableArray.Create(data)).Encode(), "can/test", ++sequence);
                byte[] reply = [0x41, 0x0C, (byte)(raw >> 8), (byte)raw];
                yield return new RawObservationEvent(new ClockTimestamp(1, (frame * 100_000L) + 1000),
                    new ObdRawEnvelopeV1(ObdRawPayloadKind.CompleteApplicationPayload, ProvenanceVerification.SyntheticDeclared, "7E8", 0x01, 0x0C,
                        null, "test", [.. reply]).Encode(), "obd/raw/test", ++sequence);
            }

            await Task.CompletedTask.ConfigureAwait(false);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>Invented CAN frames that spell a VIN, 10 ms apart for each id, and one reported loss.</summary>
    private sealed class CanSource(int ids) : IObservationSource
    {
        public SourceDescriptor Descriptor { get; } = new(
            new Provenance(
                EvidenceOrigin.Synthetic, AcquisitionMethod.Generator, ProvenanceVerification.SyntheticDeclared, "ovl.test.can", "1",
                generatorId: "ovl.test.can", generatorVersion: "1", scenarioId: "can", scenarioVersion: "1", scenarioContentHash: null, seed: 1UL),
            schemaVersion: "1.0",
            maxPayloadBytes: EvidenceLimits.MaxRawPayloadBytes,
            expectedObservationCount: ids * 6);

        public async IAsyncEnumerable<SourceEvent> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ClockSegmentAnnouncement(new ClockSegment(1, "ovl.test.can", "device-monotonic", 1_000_000));
            byte[] vin = Encoding.ASCII.GetBytes(Vin);
            long sequence = 0;
            for (int frame = 0; frame < 6; frame++)
            {
                byte[] data = frame % 3 == 2 ? vin[16..] : vin[(frame % 3 * 8)..((frame % 3 * 8) + 8)];
                for (int id = 0; id < ids; id++)
                {
                    yield return new RawObservationEvent(
                        new ClockTimestamp(1, (frame * 10_000L) + id),
                        new CanRawEnvelopeV1(1, (uint)(ids == 2 && id == 0 ? 0x7E8 : ids == 2 ? 0x7E9 : 0x100 + id), false, false, false,
                            (byte)data.Length, ImmutableArray.Create(data)).Encode(),
                        "can/test",
                        ++sequence);
                }
            }

            yield return new QualityEvent(new ClockTimestamp(1, 60_000), QualityKind.UnknownGap, "test.loss");
            await Task.CompletedTask.ConfigureAwait(false);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
