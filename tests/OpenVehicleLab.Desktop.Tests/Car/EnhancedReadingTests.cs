#if OVL_CAR
using System.Collections.Immutable;
using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Adapters.Wire.Enhanced;
using OpenVehicleLab.Adapters.Wire.Tests;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.HealthCheck;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Desktop.Car.Enhanced;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Tests.Car;

/// <summary>The battery stop, the standard context, sensor polling and the dual-anchor trial, all with invented modules.</summary>
[TestFixture]
public sealed class EnhancedReadingTests
{
    private static readonly string[] VerifiedOnly = ["7E0 2102", "7E0 2102", "7E0 2102"];
    private static readonly (bool, bool)[] Locked = [(false, false), (true, true)];
    private static readonly string[] OneCandidate = ["test.candidate"];
    private string _directory = string.Empty;

    private string Workspace => Path.Combine(_directory, "recordings");

    [SetUp]
    public void SetUp() => _directory = Directory.CreateTempSubdirectory("ovl-g4-").FullName;

    [TearDown]
    public void TearDown()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Test]
    public void APackForAModelNameOfSeveralWordsLoads()
    {
        var car = new CarProfile("invented-car", "Synthetic Grand Demo 2012", ProtocolCommand: null)
        {
            Manufacturer = "Synthetic",
            Model = "Grand Demo",
            ModelYear = 2012,
        };
        string path = Path.Combine(_directory, "pack.json");
        File.WriteAllText(path, CandidatePack.Json().Replace("\"model\":\"Demo\"", "\"model\":\"Grand Demo\"", StringComparison.Ordinal));

        VehicleDefinitionValidationResult result = EnhancedPack.Load(path, car, confirmed: true);

        Assert.That(result.ApplicabilityStatus, Is.EqualTo(VehicleDefinitionApplicabilityStatus.CandidateApplicable));
    }

    [Test]
    public void EachListedCarsMakeModelAndYearMatchItsName()
    {
        foreach (CarProfile car in CarProfile.All)
        {
            Assert.That(car.Name, Does.StartWith($"{car.Manufacturer} {car.Model} {car.ModelYear}"));
        }
    }

    [TestCase("10.9V", false, false)]
    [TestCase("11.0V", false, true)]
    [TestCase("10.9V", true, true)]
    public async Task ALowBatteryWithTheEngineOffStopsTheStart(string volts, bool engineRunning, bool starts)
    {
        var adapter = new PretendEnhancedAdapter { Raw = { ["ATRV"] = volts + "\r\r>" } };
        var model = new MultiModuleScanModel(CarBrandFamily.Generic) { EngineRunning = engineRunning };

        try
        {
            await Scan(model, adapter);
            Assert.That(starts);
        }
        catch (InvalidOperationException ex)
        {
            Assert.That((starts, ex.Message), Is.EqualTo((false, ex.Message)));
            Assert.That(ex.Message, Does.Contain("below 11.0 V with the engine off"));
        }

        Assert.That(adapter.Asked, starts ? Is.Not.Empty : Is.Empty);
        Assert.That(Directory.Exists(Workspace), Is.EqualTo(starts));
        Assert.That(adapter.Disposals, Is.EqualTo(1));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task OneScanCanBringModuleIdsAndStandardCodesForTheCheckUp(bool context)
    {
        var adapter = new PretendEnhancedAdapter()
            .Answer("7E0 1902FF", "5902FF")
            .Answer("7E0 0904", "49040154455354202D2043414C203031000000")
            .Answer("7E0 03", "43010171")
            .Answer("7B0 1902FF", "7F1911")
            .Answer("7B0 1800FF00", "580152012F");
        var model = new MultiModuleScanModel(CarBrandFamily.ToyotaLexus) { StandardContext = context };

        string session = await Scan(model, adapter);
        DiagnosticInvestigationReport report = await Read(session);

        Assert.That(model.Rows.Single(static r => r.Module.Target.TxCanId == "7B0").Text, Does.Contain("Answered (1 code, KWP 0x18)"));
        Assert.That(report.CalibrationIds.IsDefaultOrEmpty, Is.EqualTo(!context));
        Assert.That(SystemHealthMatrixBuilder.Build(report).Links, Has.Length.EqualTo(context ? 1 : 0));
        Assert.That(adapter.Asked.Any(static a => a.StartsWith("7B0 09", StringComparison.Ordinal)), Is.False);
    }

    [TestCase("7F1911", "7F1811", "Neither UDS 0x19 nor KWP 0x18 supported")]
    [TestCase("7F1933", null, "Security gateway (NRC 0x33)")]
    [TestCase("5902FF", null, "Answered (0 codes, UDS 0x19)")]
    public async Task EachRefusalIsToldApart(string uds, string? kwp, string said)
    {
        var adapter = new PretendEnhancedAdapter().Answer("7E0 1902FF", uds);
        if (kwp is not null)
        {
            adapter.Answer("7E0 1800FF00", kwp);
        }

        var model = new MultiModuleScanModel(CarBrandFamily.Generic) { StandardContext = false };

        await Scan(model, adapter);

        Assert.That(model.Rows[0].Text, Does.EndWith(said));
        Assert.That(model.Rows[1].Text, Does.EndWith("No answer"));
    }

    [Test]
    public async Task OnlyVerifiedSignalsArePolledUntilStopAndSaved()
    {
        var adapter = new PretendEnhancedAdapter().Answer("7E0 2102", "610250");
        var model = new EnhancedSensorPollModel();
        model.Load(CandidatePack.Load());
        using var stop = new CancellationTokenSource();
        model.Changed += () =>
        {
            if (model.Answers == 3)
            {
                stop.Cancel();
            }
        };

        string session = await Poll(model, adapter, stop.Token);

        Assert.That(model.Rows.Select(static r => (r.IsAskable, r.Included)), Is.EqualTo(Locked));
        Assert.That(model.Rows[0].Text, Does.Contain("Locked: Verify with Dual-Anchor Trial first"));
        Assert.That(adapter.Asked, Is.EqualTo(VerifiedOnly));
        Assert.That((await Read(session)).ObservedRawResponses, Has.Length.EqualTo(3));
        Assert.That(adapter.Disposals, Is.EqualTo(1));
    }

    [Test]
    public async Task ASignalWithoutAnAnswerEndsThePolling()
    {
        var adapter = new PretendEnhancedAdapter();
        var model = new EnhancedSensorPollModel();
        model.Load(CandidatePack.Load());

        await Poll(model, adapter, CancellationToken.None);

        Assert.That((adapter.Asked.Count, model.Answers), Is.EqualTo((1, 0)));
        Assert.That(model.Problem, Does.Contain("polling ended"));
    }

    [Test]
    public void APackBoundToAnotherCalibrationIsNotPolled()
    {
        var adapter = new PretendEnhancedAdapter().Answer("7E0 0904", "49040154455354202D2043414C203031000000");
        var model = new EnhancedSensorPollModel();
        model.Load(CandidatePack.Load(CandidatePack.Json(calibration: "OTHER")));

        Assert.ThrowsAsync<InvalidOperationException>(() => Poll(model, adapter, CancellationToken.None));

        Assert.That(adapter.Asked, Has.None.Contains("2102"));
        Assert.That(Directory.Exists(Workspace), Is.False);
    }

    [TestCase(0, true)]
    [TestCase(3, false)]
    public async Task OnlyAPassedTrialGivesAPackWithThatOneSignalPromoted(int error, bool passes)
    {
        PretendEnhancedAdapter adapter = new PretendEnhancedAdapter()
            .Answer("7E0 0904", "49040154455354202D2043414C203031000000")
            .Answer("7E0 0105", [.. Enumerable.Range(0, 20).Select(static i => $"4105{0x60 + i:X2}")])
            .Answer("7E0 2101", [.. Enumerable.Range(0, 20).Select(i => $"6101{0x60 + i + (i == 7 ? error : 0):X2}")]);
        var model = new DualAnchorTrialModel();
        model.Load(CandidatePack.Load());

        await Trial(model, adapter);
        string saved = Path.Combine(_directory, "promoted.json");

        Assert.That(model.Candidates.Select(static s => s.SignalId), Is.EqualTo(OneCandidate));
        Assert.That(model.ResultText, Does.StartWith(passes ? "Passed. 20 paired, 0 mismatched." : "NOT passed. 20 paired, 1 mismatched.")
            .And.Contain("TEST - CAL 01"));
        Assert.That(adapter.Asked.Count(static a => a == "7E0 2101"), Is.EqualTo(20));
        if (!passes)
        {
            Assert.Throws<InvalidOperationException>(() => model.SavePromoted(saved));
            Assert.That(File.Exists(saved), Is.False);
            return;
        }

        model.SavePromoted(saved);
        VehicleDefinitionPack pack = VehicleDefinitionLoader.LoadFromFile(saved).Pack!;
        Assert.That((pack.CalibrationRestriction, pack.Signals[0].Level, pack.Signals[0].DualAnchorReferenceSignal, pack.Signals[1].Level),
            Is.EqualTo(("TEST - CAL 01", (int?)2, "obd.coolant_temp", (int?)3)));
    }

    [Test]
    public async Task ASlowRecorderStillLeavesEachCandidateNearestToItsOwnAnchor()
    {
        PretendEnhancedAdapter adapter = new PretendEnhancedAdapter()
            .Answer("7E0 0105", "410560", "410561", "410562")
            .Answer("7E0 2101", "610160", "610161", "610162");
        var link = new ElmEnhancedLinkReader(await ElmEnhancedReadExecutor.StartForTrialAsync(
            adapter, CandidatePack.Load(), "test.candidate", DualAnchorTrialPlan.MaxTrialDuration));
        async IAsyncEnumerable<ImmutableArray<EnhancedReadOutcome>> Pairs()
        {
            for (int pair = 0; pair < 3; pair++)
            {
                yield return await link.ReadCandidatePairAsync(0x05, CancellationToken.None);
            }
        }

        await using var recording = new EnhancedRecording(link, "car-generic-obd2-ble", _ => Pairs());
        var ticks = new List<long>();
        await foreach (SourceEvent item in recording.ReadAsync())
        {
            if (item is RawObservationEvent raw)
            {
                ticks.Add(raw.Timestamp.Ticks);

                // The recorder is busy between a candidate and its anchor.
                if (ticks.Count % 2 == 1)
                {
                    await Task.Delay(30);
                }
            }
        }

        Assert.That(ticks, Has.Count.EqualTo(6));
        Assert.That(ticks[3] - ticks[2], Is.LessThan(ticks[2] - ticks[1]), "second pair");
        Assert.That(ticks[5] - ticks[4], Is.LessThan(ticks[4] - ticks[3]), "third pair");
    }

    private Task<string> Scan(MultiModuleScanModel model, PretendEnhancedAdapter adapter) => model.RunAsync(
        async token => new ElmEnhancedLinkReader(await ElmEnhancedReadExecutor.StartForListedFaultsAsync(
            adapter, model.Family, MultiModuleScanModel.SessionLimit, cancellationToken: token)),
        "car-generic-obd2-ble", Workspace, CancellationToken.None);

    private Task<string> Poll(EnhancedSensorPollModel model, PretendEnhancedAdapter adapter, CancellationToken stop) => model.RunAsync(
        async token => new ElmEnhancedLinkReader(await ElmEnhancedReadExecutor.StartAsync(
            adapter, model.Definition!, EnhancedSensorPollModel.SessionLimit, cancellationToken: token)),
        "car-generic-obd2-ble", Workspace, stop);

    private Task<string> Trial(DualAnchorTrialModel model, PretendEnhancedAdapter adapter) => model.RunAsync(
        async token => new ElmEnhancedLinkReader(await ElmEnhancedReadExecutor.StartForTrialAsync(
            adapter, model.Definition!, "test.candidate", DualAnchorTrialPlan.MaxTrialDuration, cancellationToken: token)),
        "test.candidate", "obd.coolant_temp", "car-generic-obd2-ble", Workspace, CancellationToken.None);

    private async Task<DiagnosticInvestigationReport> Read(string session)
    {
        ICommittedEvidenceReader reader = await new SqliteSessionStore(Workspace).OpenTerminalSnapshotAsync(session, readBatchSize: 256);
        await using (reader)
        {
            return await DiagnosticSessionReplay.InvestigateSessionAsync(reader, null, [], null, null);
        }
    }
}
#endif
