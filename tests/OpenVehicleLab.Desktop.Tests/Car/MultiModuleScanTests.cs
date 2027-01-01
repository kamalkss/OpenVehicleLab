#if OVL_CAR
using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire.Enhanced;
using OpenVehicleLab.Adapters.Wire.Tests;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Desktop.Car;
using OpenVehicleLab.Desktop.Car.Enhanced;
using OpenVehicleLab.Storage.Sqlite;
using static OpenVehicleLab.Desktop.Tests.Lifecycle.WindowAndMonitorLifecycleTests;

namespace OpenVehicleLab.Desktop.Tests.Car;

/// <summary>The multi-module fault scan (gate G4), against invented modules only.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class MultiModuleScanTests
{
    private const string OneCode = "5902FF01713009";
    private static readonly string[] EngineOnly = ["7E0 1902FF"];
    private string _directory = string.Empty;
    private string _policy = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _directory = Directory.CreateTempSubdirectory("ovl-scan-").FullName;
        _policy = Path.Combine(_directory, OpenPolicyLocation.FileName);
    }

    [TearDown]
    public void TearDown()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Test]
    public async Task EveryListedModuleIsAskedAndItsAnswerIsSavedWithTheRecording()
    {
        var adapter = new PretendEnhancedAdapter().Answer("7E0 1902FF", OneCode).Answer("7B0 1902FF", "7F1933").Answer("7C0 1902FF", "7F1911");
        var model = new MultiModuleScanModel(CarBrandFamily.ToyotaLexus);

        string session = await Run(model, adapter, "car-generic-obd2.toyotalexus-ble");
        DiagnosticInvestigationReport report = await Read(session);

        Assert.Multiple(() =>
        {
            Assert.That(model.Rows.Select(static r => r.Status), Is.EqualTo((MultiModuleScanStatus[])
            [
                MultiModuleScanStatus.Answered, MultiModuleScanStatus.NoAnswer, MultiModuleScanStatus.NoAnswer, MultiModuleScanStatus.NoAnswer,
                MultiModuleScanStatus.SecurityGateway, MultiModuleScanStatus.NotSupported, MultiModuleScanStatus.NoAnswer, MultiModuleScanStatus.NoAnswer,
            ]));
            Assert.That(model.Rows[0].Text, Does.Contain("Answered (1 code, UDS 0x19)"));
            Assert.That(model.Rows[4].Text, Does.Contain("Security gateway (NRC 0x33)"));
            Assert.That(report.ReportedDtcs.Select(static c => c.ReportingEcu), Does.Contain("7E8"));
            Assert.That(report.ObservedRawResponses.Select(static r => r.SourceEcu), Does.Contain("7B8").And.Contain("758:2A"));
            Assert.That(report.VehicleProfile.Manufacturer, Is.EqualTo("Toyota / Lexus (chosen by you)"));
        });
    }

    [TestCase(CarBrandFamily.Vag, "713 1902FF", "77D")]
    [TestCase(CarBrandFamily.HondaAcura, "DA28F1 1902FF", "18DAF128")]
    public async Task OtherMakeGroupsAreReadOnTheirOwnAddresses(CarBrandFamily family, string question, string module)
    {
        var adapter = new PretendEnhancedAdapter { ReplyIds = { ["713"] = "77D" } }.Answer(question, OneCode);
        var model = new MultiModuleScanModel(family);

        await Run(model, adapter, "car-generic-obd2-ble");

        Assert.That(model.Rows.Single(r => r.Module.Target.Module == module).Status, Is.EqualTo(MultiModuleScanStatus.Answered));
    }

    [Test]
    public async Task StopKeepsWhatWasReadAndAsksNothingMore()
    {
        var adapter = new PretendEnhancedAdapter().Answer("7E0 1902FF", OneCode);
        var model = new MultiModuleScanModel(CarBrandFamily.Generic);
        using var stop = new CancellationTokenSource();
        model.Changed += () =>
        {
            if (model.Rows[0].Status == MultiModuleScanStatus.Answered)
            {
                stop.Cancel();
            }
        };

        string session = await Run(model, adapter, "car-generic-obd2-ble", stop.Token);

        Assert.That(adapter.Asked.Where(static a => a.EndsWith("1902FF", StringComparison.Ordinal)), Is.EqualTo(EngineOnly));
        Assert.That(model.Rows[1].Status, Is.EqualTo(MultiModuleScanStatus.Waiting));
        Assert.That((await Read(session)).ObservedRawResponses, Is.Not.Empty);
    }

    [Test]
    public async Task AModuleLeftOutOfTheListIsNotAsked()
    {
        var adapter = new PretendEnhancedAdapter();
        var model = new MultiModuleScanModel(CarBrandFamily.Generic);
        model.Include(1, false);

        await Run(model, adapter, "car-generic-obd2-ble");

        Assert.That(adapter.Asked, Is.EqualTo(EngineOnly));
    }

    [Test]
    public void APermissionToReadTheCarDoesNotAllowTheScan() => RunStaWpfTest(async () =>
    {
        var adapters = new PretendAdapters(_policy);
        await Allow(adapters, scopes: null);
        var opened = new List<string>();
        MultiModuleScanView view = View(adapters, opened);
        await Ready(view);

        PermissionPanelTests.Click(view.StartButton);
        await view.Job;

        Assert.That(view.StatusText, Does.Contain("Not opened (G4BleEnhancedRead)"));
        Assert.That(adapters.Commands, Is.Empty);
        Assert.That(opened, Is.Empty);
    });

    [TestCase(1)]
    [TestCase(2)]
    public void APermissionToReadTheCarAllowsNeitherPollingNorATrial(int mode) => RunStaWpfTest(async () =>
    {
        var adapters = new PretendAdapters(_policy);
        await Allow(adapters, scopes: null);
        string pack = Path.Combine(_directory, "pack.json");
        File.WriteAllText(pack, CandidatePack.Json());
        MultiModuleScanView view = View(adapters, []);
        view.SelectedMode = mode;
        view.ConfirmedPack = true;
        view.LoadPack(pack);
        await Ready(view);

        PermissionPanelTests.Click(view.StartButton);
        await view.Job;

        Assert.That(view.StatusText, Does.Contain("Not opened (G4BleEnhancedRead)"));
        Assert.That(adapters.Commands, Is.Empty);
        Assert.That(view.CanSavePromoted, Is.False);
    });

    [Test]
    public void WithTheG4PermissionTheScanIsRecordedAndOpened() => RunStaWpfTest(async () =>
    {
        var adapters = new PretendAdapters(_policy);
        await Allow(adapters, [OpenScope.G4BleEnhancedRead]);
        var opened = new List<string>();
        MultiModuleScanView view = View(adapters, opened);
        await Ready(view);

        PermissionPanelTests.Click(view.StartButton);
        await view.Job;

        Assert.That(opened, Has.Count.EqualTo(1), view.StatusText);
        Assert.That(adapters.CarCommands, Is.EqualTo((string[])["1902FF", "1902FF"]));
        Assert.That(adapters.Closed, Is.EqualTo(adapters.Opened));
    });

    [Test]
    public void ClosingTheViewEndsTheScanAndClosesTheLink() => RunStaWpfTest(async () =>
    {
        var adapters = new PretendAdapters(_policy) { HangOnConnect = true };
        await Allow(adapters, [OpenScope.G4BleEnhancedRead]);
        MultiModuleScanView view = View(adapters, []);
        await Ready(view);
        PermissionPanelTests.Click(view.StartButton);
        Assert.That(view.IsBusy);

        await view.ShutdownAsync();

        Assert.That(view.IsBusy, Is.False);
        Assert.That(adapters.CarCommands, Is.Empty);
        Assert.That(adapters.Closed, Is.EqualTo(adapters.Opened));
    });

    [Test]
    public void TheScreenSaysWhatItWillNeverDoAndGivesTheG4PermissionDetails() => RunStaWpfTest(async () =>
    {
        var copied = new List<string>();
        MultiModuleScanView view = View(new PretendAdapters(_policy), [], copied.Add);
        await Ready(view);

        PermissionPanelTests.Click(view.CopyButton);

        Assert.Multiple(() =>
        {
            Assert.That(view.BannerText, Is.EqualTo(
                "Parked car only. Read-only G4 scan: never clears codes, never probes airbag/camera modules, never reads VIN."));
            Assert.That(view.ModuleLines, Has.Some.Contains("Engine").And.Some.Contains("7E0 → 7E8"));
            Assert.That(view.ExcludedText, Does.Contain("715").And.Contain("737").And.Contain("780"));
            Assert.That(copied.Single(), Does.Contain("G4BleEnhancedRead").And.Not.Contain("G3"));
        });
    });

    private static async Task Ready(MultiModuleScanView view)
    {
        PermissionPanelTests.Click(view.SearchButton);
        await view.Job;
        view.SelectedAdapter = 0;
    }

    private async Task Allow(PretendAdapters adapters, OpenScope[]? scopes)
    {
        AdapterSearch search = await adapters.Ble.SearchAsync(CancellationToken.None);
        PermissionRequest request = search.Found.Single(static a => a is { CanConnect: true, LooksLikeAdapter: true }).Permission()!;
        var writer = new PermissionWriter(_policy, static () => DateTimeOffset.UtcNow);
        Assert.That(writer.Allow(scopes is null ? request : request with { Scopes = [.. scopes] }).Succeeded);
    }

    private MultiModuleScanView View(PretendAdapters adapters, List<string> opened, Action<string>? copy = null) => new(
        async token => await MultiModuleAdapters.SearchAsync(adapters.Ble, usb: null, j2534: null, token),
        () => Path.Combine(_directory, "recordings"),
        (_, session) => opened.Add(session),
        copy ?? (static _ => { }));

    private async Task<string> Run(
        MultiModuleScanModel model, PretendEnhancedAdapter adapter, string scenario, CancellationToken stop = default) =>
        await model.RunAsync(
            async token => new ElmEnhancedLinkReader(await ElmEnhancedReadExecutor.StartForListedFaultsAsync(
                adapter, model.Family, MultiModuleScanModel.SessionLimit, cancellationToken: token)),
            scenario, Path.Combine(_directory, "recordings"), stop);

    private async Task<DiagnosticInvestigationReport> Read(string session)
    {
        ICommittedEvidenceReader reader = await new SqliteSessionStore(Path.Combine(_directory, "recordings"))
            .OpenTerminalSnapshotAsync(session, readBatchSize: 256);
        await using (reader)
        {
            return await DiagnosticSessionReplay.InvestigateSessionAsync(reader, null, [], null, null);
        }
    }
}
#endif
