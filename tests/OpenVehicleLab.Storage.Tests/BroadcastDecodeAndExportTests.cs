using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Cli;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics.Dbc;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;
using static OpenVehicleLab.Storage.Tests.TwoClockCanSource;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>CAR-10: decoding and exporting recorded broadcasts from a real SQLite session. Every frame and name is invented.</summary>
[TestFixture]
public sealed class BroadcastDecodeAndExportTests
{
    private const string SessionId = "broadcast-01";

    private const string Definitions = """
        BO_ 256 PEDAL: 3 ECU
         SG_ POSITION : 23|8@0+ (0.005,0) [0|1] "" XXX
         SG_ GEAR : 7|4@0+ (1,0) [0|0] "" XXX
        BO_ 2564485392 LONG_ID: 2 ECU
         SG_ ANGLE : 3|12@0- (0.5,0) [-100|100] "deg" XXX
        VAL_ 256 GEAR 0 "P" 1 "R" ;
        """;

    private static readonly SourceEvent[] Recording =
    [
        Computer,
        Reply(1_000, "010C reply"),
        Reader,
        Frame(2, 0, 0x100, "0000C8"),
        Frame(2, 5, 0x18DAF110, "F801", extended: true),
        Reply(9_000_000, "010D reply"),
        Lost(2, 6, 4),
        Frame(2, 7, 0x100, "7000FF"),
        Frame(2, 7, 0x100, "0000"),
        Frame(2, 8, 0x100, "000000", extended: true),
        Frame(2, 9, 0x7FF, "1122334455667788"),
        Raw(2, 10, 0x100, false, true, false, 8, []),
        Raw(2, 11, 0, false, false, true, 0, []),
        Broken(2, 12),
        Frame(2, 1_234_567, 0x001, ""),
    ];

    [Test]
    public async Task BroadcastsAreDecodedNextToRepliesOnTheirOwnClock()
    {
        using var workspace = new TempWorkspace("ovl-dbc-decode");
        await using ICommittedEvidenceReader reader = await RecordAsync(workspace, Recording);
        var tally = new BroadcastDecodeTally();
        List<DecodedBroadcastSample> samples = [];
        await foreach (DecodedBroadcastSample sample in DbcBroadcastDecoder.DecodeAsync(reader, Database(), tally))
        {
            samples.Add(sample);
        }

        const int Reviewed = 1;
        Assert.That(samples, Is.EqualTo(new[]
        {
            new DecodedBroadcastSample(2, 2, 0, 1, 0x100, false, "POSITION", 200, 1.000m, null, "", SampleValidity.Valid, false, Reviewed),
            new DecodedBroadcastSample(2, 2, 0, 1, 0x100, false, "GEAR", 0, 0m, "P", "", SampleValidity.Valid, false, Reviewed),
            new DecodedBroadcastSample(3, 2, 5, 1, 0x18DAF110, true, "ANGLE", -2047, -1023.5m, null, "deg", SampleValidity.Valid, true, Reviewed),
            new DecodedBroadcastSample(6, 2, 7, 1, 0x100, false, "POSITION", 255, 1.275m, null, "", SampleValidity.Valid, true, Reviewed),
            new DecodedBroadcastSample(6, 2, 7, 1, 0x100, false, "GEAR", 7, 7m, null, "", SampleValidity.Valid, false, Reviewed),
            new DecodedBroadcastSample(7, 2, 7, 1, 0x100, false, "POSITION", null, null, null, "", SampleValidity.Invalid, false, Reviewed),
            new DecodedBroadcastSample(7, 2, 7, 1, 0x100, false, "GEAR", null, null, null, "", SampleValidity.Invalid, false, Reviewed),
            new DecodedBroadcastSample(8, 2, 8, 1, 0x100, true, "POSITION", null, null, null, "", SampleValidity.Invalid, false, Reviewed),
            new DecodedBroadcastSample(8, 2, 8, 1, 0x100, true, "GEAR", null, null, null, "", SampleValidity.Invalid, false, Reviewed),
        }));
        Assert.That(
            (tally.DecodedFrames, tally.MismatchedFrames, tally.UnknownFrames, tally.FramesWithoutData, tally.UnreadableRecords, tally.GapRecords, tally.OtherRecords),
            Is.EqualTo((3L, 2L, 2L, 2L, 1L, 1L, 2L)),
            "Every one of the 13 records is accounted for.");
    }

    [Test]
    public async Task TheExportHoldsExactlyTheReceivedBytesAndTimes()
    {
        using var workspace = new TempWorkspace("ovl-savvy");
        SavvyCanExportResult result;
        await using (ICommittedEvidenceReader reader = await RecordAsync(workspace, Recording))
        {
            result = await SavvyCanCsvExporter.ExportAsync(reader, Path.Combine(workspace.RootPath, "out"));
        }

        // The columns stay in place, but a byte that was not received stays empty.
        const string Expected =
            "Time Stamp,ID,Extended,Dir,Bus,LEN,D1,D2,D3,D4,D5,D6,D7,D8\n"
            + "0000,00000100,false,Rx,1,3,00,00,C8,,,,,\n"
            + "5000,18DAF110,true,Rx,1,2,F8,01,,,,,,\n"
            + "7000,00000100,false,Rx,1,3,70,00,FF,,,,,\n"
            + "7000,00000100,false,Rx,1,2,00,00,,,,,,\n"
            + "8000,00000100,true,Rx,1,3,00,00,00,,,,,\n"
            + "9000,000007FF,false,Rx,1,8,11,22,33,44,55,66,77,88\n"
            + "1234567000,00000001,false,Rx,1,0,,,,,,,,\n";
        SavvyCanExportFile file = result.Files.Single();
        byte[] csv = File.ReadAllBytes(Path.Combine(result.OutputDirectory, file.FileName));
        Assert.That(Encoding.ASCII.GetString(csv), Is.EqualTo(Expected));
        Assert.That(file.Sha256, Is.EqualTo("sha256:" + Convert.ToHexStringLower(SHA256.HashData(csv))));
        Assert.That((file.ClockSegmentId, file.FrameCount, file.TimesRoundedDown), Is.EqualTo((2, 7L, false)));
        Assert.That((result.RemoteRequestsLeftOut, result.ErrorFramesLeftOut, result.UnreadableRecords, result.GapRecordCount, result.KnownLostCount),
            Is.EqualTo((1L, 1L, 1L, 1L, 4L)));

        JsonElement manifest = JsonDocument.Parse(File.ReadAllText(result.ManifestFilePath)).RootElement;
        JsonElement gap = manifest.GetProperty("QualityEvents").EnumerateArray().Single();
        Assert.That(gap.GetProperty("Kind").GetString(), Is.EqualTo("KnownGap"));
        Assert.That(gap.GetProperty("ClockSegmentId").GetInt32(), Is.EqualTo(2));
        Assert.That(gap.GetProperty("Ticks").GetInt64(), Is.EqualTo(6));
        Assert.That(gap.GetProperty("KnownCount").GetInt64(), Is.EqualTo(4));
        Assert.That(manifest.GetProperty("Origin").GetString(), Is.EqualTo("Synthetic"));
        Assert.That(manifest.GetProperty("RemoteRequestsLeftOut").GetInt64(), Is.EqualTo(1));
        Assert.That(File.ReadAllText(result.ManifestFilePath), Does.Not.Contain(workspace.RootPath.Replace("\\", "\\\\", StringComparison.Ordinal)));
    }

    [Test]
    public async Task AReaderThatRestartedGivesOneFileForEachClock()
    {
        using var workspace = new TempWorkspace("ovl-savvy-clocks");
        await using ICommittedEvidenceReader reader = await RecordAsync(
            workspace, [Reader, Frame(2, 900, 0x100, "01"), ReaderAfterRestart, Frame(3, 10, 0x100, "02"), Frame(3, 20, 0x100, "03")]);

        SavvyCanExportResult result = await SavvyCanCsvExporter.ExportAsync(reader, Path.Combine(workspace.RootPath, "out"));

        Assert.That(result.Files.Select(f => (f.ClockSegmentId, f.FrameCount)), Is.EqualTo(new[] { (2, 1L), (3, 2L) }));
        Assert.That(Rows(result, 0), Is.EqualTo(Lines("900000,00000100,false,Rx,1,1,01,,,,,,,")));
        Assert.That(Rows(result, 1), Is.EqualTo(Lines("10000,00000100,false,Rx,1,1,02,,,,,,,", "20000,00000100,false,Rx,1,1,03,,,,,,,")));
    }

    [Test]
    public async Task AFasterClockIsRoundedDownAndTheManifestSaysSo()
    {
        using var workspace = new TempWorkspace("ovl-savvy-fast");
        var fast = new ClockSegmentAnnouncement(new Core.Time.ClockSegment(2, "ovl-sim", "fast", 3_000_000));
        await using ICommittedEvidenceReader reader = await RecordAsync(workspace, [fast, Frame(2, 29_999, 0x100, "01"), Frame(2, long.MaxValue, 0x100, "02")]);

        SavvyCanExportResult result = await SavvyCanCsvExporter.ExportAsync(reader, Path.Combine(workspace.RootPath, "out"));

        Assert.That(Rows(result, 0).Select(r => r.Split(',')[0]), Is.EqualTo(Lines("9999", "3074457345618258602")));
        Assert.That(result.Files[0].TimesRoundedDown, Is.True);
    }

    [Test]
    public async Task ATimeThatDoesNotFitIsRefusedAndLeavesNothingBehind()
    {
        using var workspace = new TempWorkspace("ovl-savvy-overflow");
        await using ICommittedEvidenceReader reader = await RecordAsync(workspace, [Reader, Frame(2, 1, 0x100, "01"), Frame(2, long.MaxValue, 0x100, "02")]);

        Assert.ThrowsAsync<InvalidDataException>(() => SavvyCanCsvExporter.ExportAsync(reader, Path.Combine(workspace.RootPath, "exports", "out")));
        Assert.That(Directory.EnumerateFileSystemEntries(Path.Combine(workspace.RootPath, "exports")), Is.Empty);
    }

    [Test]
    public async Task TheCommandExportsAndNeverOverwrites()
    {
        using var workspace = new TempWorkspace("ovl-savvy-cli");
        await (await RecordAsync(workspace, Recording)).DisposeAsync();
        string target = Path.Combine(workspace.RootPath, "out");
        string[] arguments = ["export-can", "--workspace", workspace.RootPath, "--session", SessionId, "--output", target];

        (int code, string output, string error) = Run(arguments);
        Assert.That(code, Is.Zero, error);
        Assert.That(output, Does.Contain("Frames: 7").And.Contain("Origin: Synthetic").And.Contain("remote requests: 1").And.Contain("private"));
        string csv = Directory.GetFiles(target, "*.csv").Single();
        byte[] before = File.ReadAllBytes(csv);

        Assert.That(Run(arguments).Code, Is.EqualTo(8), "The folder exists.");
        Assert.That(File.ReadAllBytes(csv), Is.EqualTo(before));
        Assert.That(Run([.. arguments[..^1], Path.Combine(workspace.RootPath, "other"), "--require-complete"]).Code, Is.EqualTo(5), "Four frames were lost.");
        Assert.That(Directory.Exists(Path.Combine(workspace.RootPath, "other")), Is.False);
    }

    [Test]
    public async Task TheCommandRefusesWhatItCannotExport()
    {
        using var workspace = new TempWorkspace("ovl-savvy-refuse");
        await (await RecordAsync(workspace, [Computer, Reply(1, "only a reply")])).DisposeAsync();
        string target = Path.Combine(workspace.RootPath, "out");

        (int code, _, string error) = Run(["export-can", "--workspace", workspace.RootPath, "--session", SessionId, "--output", target]);
        Assert.That(code, Is.EqualTo(9));
        Assert.That(error, Does.Contain("no CAN data frames"));
        Assert.That(Directory.Exists(target), Is.False);
        Assert.That(Run(["export-can", "--workspace", workspace.RootPath, "--session", "missing", "--output", target]).Code, Is.EqualTo(4));
        Assert.That(Run(["export-can", "--workspace", workspace.RootPath, "--session", SessionId]).Code, Is.EqualTo(2));
        Assert.That(Run(["export-can", "--port", "COM1"]).Code, Is.EqualTo(2));
    }

    private static async Task<ICommittedEvidenceReader> RecordAsync(TempWorkspace workspace, SourceEvent[] events)
    {
        var store = new SqliteSessionStore(workspace.RootPath);
        await using var source = new TwoClockCanSource(events);
        RecordingResult result = await RecordingCoordinator.RecordAsync(source, store, RecordingOptions.Default, SessionId);
        Assert.That(result.FinalizationConfirmed, Is.True, result.FailureDetail);
        return await store.OpenTerminalSnapshotAsync(SessionId);
    }

    private static DbcDatabase Database()
    {
        DbcParseResult result = DbcParser.Parse(Encoding.UTF8.GetBytes(Definitions), "invented.dbc");
        return result.Database ?? throw new InvalidOperationException(string.Join('\n', result.Diagnostics));
    }

    private static string[] Lines(params string[] lines) => lines;

    private static string[] Rows(SavvyCanExportResult result, int file) =>
        File.ReadAllLines(Path.Combine(result.OutputDirectory, result.Files[file].FileName))[1..];

    private static (int Code, string Output, string Error) Run(string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = CommandDispatcher.Run(arguments, output, error);
        return (code, output.ToString(), error.ToString());
    }
}
