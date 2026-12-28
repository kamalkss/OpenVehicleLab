using System.IO;
using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Can;

namespace OpenVehicleLab.Desktop.Tests.Can;

/// <summary>The DBC overlay and the SavvyCAN export of the raw CAN view. The DBC text and all frames are invented.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class CanFrameOverlayAndExportTests
{
    private const string Dbc = """
        VERSION ""

        BO_ 256 DEMO_COUNTER: 2 Vector__XXX
         SG_ Counter : 8|8@1+ (1,0) [0|250] "steps" Vector__XXX
         SG_ Low : 0|8@1+ (0.5,-40) [0|0] "degC" Vector__XXX

        BO_ 2147483904 DEMO_LONG: 8 Vector__XXX
         SG_ Level : 0|8@1+ (1,0) [0|0] "%" Vector__XXX

        BO_ 1024 DEMO_MODE: 1 Vector__XXX
         SG_ Mode : 0|8@1+ (1,0) [0|0] "" Vector__XXX

        VAL_ 1024 Mode 34 "Sport" 17 "Normal" ;
        """;

    private string _root = string.Empty;
    private string _sessionId = string.Empty;
    private string _dbcPath = string.Empty;

    [SetUp]
    public async Task Record()
    {
        _root = Path.Combine(Path.GetTempPath(), $"ovl-can-overlay-{Guid.NewGuid():N}");
        _sessionId = await DesktopSessionService.RecordSyntheticCanSessionAsync(_root);
        _dbcPath = Path.Combine(_root, "demo.dbc");
        await File.WriteAllTextAsync(_dbcPath, Dbc);
    }

    [TearDown]
    public void RemoveWorkspace() => Directory.Delete(_root, recursive: true);

    [Test]
    public async Task TheSelectedFrameIsDecodedWithUnitRangeWarningAndEvidenceLevel()
    {
        using CanFrameViewModel model = await LoadedAsync();
        Assert.That(await model.LoadDbcAsync(_dbcPath), Is.True, string.Join(" / ", model.DbcMessages));
        Assert.That(model.DbcStatus, Does.Contain("demo.dbc").And.Contain("3 messages").And.Contain("Unconfirmed"));
        Assert.That(model.DbcStatus, Does.Not.Contain(_root));

        SelectFrame(model, "0x100", "FE FF");
        Assert.That(model.SignalsHeader, Does.Contain("0x100").And.Contain("DEMO_COUNTER"));
        CanSignalRow counter = model.Signals.Single(s => s.Name == "Counter");
        Assert.That((counter.Value, counter.Unit), Is.EqualTo(("255", "steps")));
        Assert.That(counter.State, Does.Contain("Outside the declared range 0 to 250"));
        Assert.That(counter.Evidence, Is.EqualTo("Unconfirmed (Level 1)"));
        CanSignalRow low = model.Signals.Single(s => s.Name == "Low");
        Assert.That((low.Value, low.Unit, low.State), Is.EqualTo(("87", "degC", "Decoded")));
    }

    [Test]
    public async Task AFrameThatIsTooShortHasNoValueAndNeverZero()
    {
        using CanFrameViewModel model = await LoadedAsync();
        await model.LoadDbcAsync(_dbcPath);

        SelectFrame(model, "0x00000100", "03 41 0C 7F");
        CanSignalRow level = model.Signals.Single();
        Assert.That(level.Value, Is.EqualTo("Invalid"));
        Assert.That(level.State, Does.Contain("4 bytes").And.Contain("8"));
        Assert.That(level.Evidence, Is.EqualTo("Unconfirmed (Level 1)"));
    }

    [Test]
    public async Task TheByIdViewDecodesTheLatestFrameAtThePosition()
    {
        using CanFrameViewModel model = await LoadedAsync();
        await model.LoadDbcAsync(_dbcPath);
        model.ShowById(true);
        model.SelectId(new CanIdKey(1, 0x400, false));

        Assert.That(model.Signals.Single().Value, Is.EqualTo("Sport (34)"));
        await model.StepAsync(-3);
        Assert.That(model.Signals.Single().Value, Is.EqualTo("Normal (17)"), "the selected identifier follows the position");

        model.SelectId(new CanIdKey(1, 0x300, false));
        Assert.That(model.Signals, Is.Empty);
        Assert.That(model.SignalsHeader, Does.Contain("no definition for 0x300"));
    }

    [Test]
    public async Task ABrokenDbcIsRefusedWithReasonsAndTheOldOneStays()
    {
        using CanFrameViewModel model = await LoadedAsync();
        string bad = Path.Combine(_root, "bad.dbc");
        await File.WriteAllTextAsync(bad, "BO_ 256 X: 2 A\n SG_ Broken : 0|0@1+ (1,0) [0|0] \"\" A\nBO_ not a message\n");

        Assert.That(await model.LoadDbcAsync(bad), Is.False);
        Assert.That(model.HasDbc, Is.False);
        Assert.That(model.DbcStatus, Does.StartWith("Refused").And.Contain("bad.dbc"));
        Assert.That(model.DbcMessages, Is.Not.Empty);
        Assert.That(await model.LoadDbcAsync(Path.Combine(_root, "missing.dbc")), Is.False);

        await model.LoadDbcAsync(_dbcPath);
        Assert.That(await model.LoadDbcAsync(bad), Is.False);
        Assert.That(model.HasDbc, Is.True);
        Assert.That(model.DbcStatus, Does.Contain("'demo.dbc' stays in use"));

        model.ClearDbc();
        Assert.That((model.HasDbc, model.Signals.Count), Is.EqualTo((false, 0)));
        Assert.That(model.DbcMessages, Is.Empty);
    }

    [Test]
    public async Task TheDbcIsReadAwayFromTheCallingThread()
    {
        using CanFrameViewModel model = await LoadedAsync();
        int caller = Environment.CurrentManagedThreadId, reader = caller;
        model.DbcReader = path =>
        {
            reader = Environment.CurrentManagedThreadId;
            return OpenVehicleLab.Core.Diagnostics.Dbc.DbcParser.LoadFromFile(path);
        };

        Assert.That(await model.LoadDbcAsync(_dbcPath), Is.True, string.Join(" / ", model.DbcMessages));
        Assert.That(reader, Is.Not.EqualTo(caller));
    }

    [Test]
    public async Task TheExportWritesTheFilesAwayFromTheCallingThreadAndSaysWhatIsMissing()
    {
        using CanFrameViewModel model = await LoadedAsync();
        string folder = Path.Combine(_root, "out", "export");
        int caller = Environment.CurrentManagedThreadId, writer = caller;
        CanFrameViewModel.SavvyCanExporter real = model.Exporter;
        model.Exporter = (workspace, session, directory, ct) =>
        {
            writer = Environment.CurrentManagedThreadId;
            return real(workspace, session, directory, ct);
        };

        Assert.That(await model.ExportSavvyCanAsync(folder), Is.True, model.ExportStatus);
        Assert.That(writer, Is.Not.EqualTo(caller));

        string manifest = Path.Combine(folder, "manifest.json");
        Assert.That(File.Exists(manifest), Is.True);
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(manifest));
        long frames = document.RootElement.GetProperty("FrameCount").GetInt64();
        Assert.That(Directory.GetFiles(folder, "*.csv").Sum(f => File.ReadLines(f).Count() - 1), Is.EqualTo(frames));
        Assert.That(model.ExportStatus, Does.Contain($"{frames} frames").And.Contain(manifest));
        Assert.That(model.ExportStatus, Does.Contain("Left out").And.Contain("1 remote request").And.Contain("1 error frame").And.Contain("unreadable"));
        Assert.That(model.ExportStatus, Does.Contain("private data"));
    }

    [Test]
    public async Task AnExportNeverOverwritesAndNeedsARecording()
    {
        using var empty = new CanFrameViewModel();
        Assert.That(await empty.ExportSavvyCanAsync(Path.Combine(_root, "none")), Is.False);
        Assert.That(empty.ExportStatus, Does.Contain("No raw CAN session"));

        using CanFrameViewModel model = await LoadedAsync();
        string existing = Directory.CreateDirectory(Path.Combine(_root, "mine")).FullName;
        Assert.That(await model.ExportSavvyCanAsync(existing), Is.False);
        Assert.That(model.ExportStatus, Does.StartWith("Nothing was exported"));
        Assert.That(Directory.EnumerateFileSystemEntries(existing), Is.Empty);
    }

    [Test]
    public async Task SteppingReadsTheNextPartOfALongRecording()
    {
        using var model = new CanFrameViewModel(
            static (workspace, session, ct) => DesktopSessionService.OpenCanFramesReadOnlyAsync(workspace, session, new CanFrameProjectionOptions { MaxRetainedRows = 5 }, ct),
            static (workspace, ct) => DesktopSessionService.RecordSyntheticCanSessionAsync(workspace, ct),
            blockSize: 5);
        await model.LoadAsync(_root, _sessionId);
        model.ShowById(true);
        Assert.That(model.ById.Position, Is.EqualTo(5));

        Assert.That(await model.StepAsync(1), Is.True);
        Assert.That(model.ById.Position, Is.EqualTo(1));
        Assert.That(model.ById.PositionText, Does.Contain("frame record 6 of 13").And.Contain("counts start at record 6"));
        Assert.That(await model.StepAsync(-1), Is.True);
        Assert.That(model.ById.PositionText, Does.Contain("frame record 5 of 13"));
        await model.StepAsync(-4);
        Assert.That(await model.StepAsync(-1), Is.False);
    }

    [Test]
    public async Task AnotherSessionClearsTheByIdViewAndTheExportText()
    {
        using CanFrameViewModel model = await LoadedAsync();
        await model.LoadDbcAsync(_dbcPath);
        model.ShowById(true);
        model.SelectId(new CanIdKey(1, 0x100, false));
        await model.ExportSavvyCanAsync(Path.Combine(_root, "out"));

        await model.SetActiveSessionAsync(_root, "another", visible: false);
        Assert.That((model.IdRows.Count, model.Signals.Count, model.ExportStatus), Is.EqualTo((0, 0, string.Empty)));
        Assert.That(model.HasDbc, Is.True, "the definitions belong to the person's choice, not to one recording");
    }

    private async Task<CanFrameViewModel> LoadedAsync()
    {
        var model = new CanFrameViewModel();
        Assert.That(await model.LoadAsync(_root, _sessionId), Is.True, model.Status);
        return model;
    }

    private static void SelectFrame(CanFrameViewModel model, string id, string bytes) =>
        Assert.That(model.SelectAppendIndex(model.Page.First(r => r.Id == id && r.Bytes == bytes).AppendIndex), Is.True);
}
