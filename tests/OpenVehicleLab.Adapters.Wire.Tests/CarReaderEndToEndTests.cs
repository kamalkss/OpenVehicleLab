using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Storage.Sqlite;
using OpenVehicleLab.TestSupport;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>The real car-reader firmware logic, the permission gate, the app's session and SQLite, joined together.</summary>
[TestFixture]
public sealed class CarReaderEndToEndTests
{
    private static readonly string[] Permitted = ["--active", "--flow"];

    private static ElmApprovedOperation Op(string command) =>
        ElmOperationPolicy.TryGetApprovedByCommand(command, out ElmApprovedOperation? op) ? op! : throw new ArgumentException(command);

    private static CarReaderTransport OpenBench(PretendCarBench bench) =>
        CarReaderTransport.Open(bench.Config, CarReaderTarget.BenchPretendCar, bench.Endpoint, TimeSpan.FromMinutes(30));

    private static ElmAcquisitionSession NewSession(CarProfile car) =>
        new(ElmConnectionProfile.CreateCarReader(car, CarReaderTarget.BenchPretendCar));

    private static async Task<(RecordingResult Result, List<ElmAcquisitionObservation> Seen)> RecordAsync(
        ElmAcquisitionSession session, PretendCarBench bench, int cycles, params string[] commands)
    {
        var seen = new List<ElmAcquisitionObservation>();
        await using ElmObservationSource source = session.CreateRecordingSource(commands.Select(Op), TimeSpan.Zero, cycles, seen.Add);
        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source, new SqliteSessionStore(bench.Workspace), RecordingOptions.Default, "car-test", CancellationToken.None);
        return (result, seen);
    }

    [Test]
    public async Task OurOwnReaderIsNeverSentTheAdapterVoltageCommandOrSeveralValues()
    {
        using PretendCarBench bench = new PretendCarBench(Permitted).Grant(OpenScope.BenchPretendCar);
        await using CarReaderTransport link = OpenBench(bench);

        Assert.ThrowsAsync<InvalidOperationException>(async () => await link.WriteCommandAsync("ATRV\r", CancellationToken.None));
        Assert.ThrowsAsync<InvalidOperationException>(async () => await link.WriteCommandAsync("010C0D\r", CancellationToken.None));
    }

    [TestCase("lexus-is250-2011", "7E8", "7E9", Category = "Slow")]
    [TestCase("honda-crv-2015", "18DAF110", "18DAF11E", Category = "Slow")]
    [Category("Slow")]
    public async Task ReadsValuesFaultsAndFreezeFrameAndSavesThemAsLiveData(string carId, string engine, string gearbox)
    {
        CarProfile car = CarProfile.All.Single(c => c.Id == carId);
        string[] arguments = car == CarProfile.HondaCrV ? [.. Permitted, "--honda", "--codes", "12"] : [.. Permitted, "--codes", "12"];
        using PretendCarBench bench = new PretendCarBench(arguments).Grant(OpenScope.BenchPretendCar);
        await using ElmAcquisitionSession session = NewSession(car);

        await session.ConnectAsync(OpenBench(bench));
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Ready));
        Assert.That(session.DiscoveredSupportedPids, Does.Contain((byte)0x0C).And.Contain((byte)0x5C).And.Not.Contain((byte)0x23));

        // 0123 is not supported by this car, so it must never be asked.
        (RecordingResult result, List<ElmAcquisitionObservation> seen) = await RecordAsync(session, bench, 11, "010C", "0105", "0123");

        Assert.Multiple(() =>
        {
            Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.StoppedNormally), result.FailureDetail);
            Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete), string.Join(",", result.CompletenessReasons));
            // The pretend car has no check numbers and no module name. It is asked for them once, and that is all.
            Assert.That(seen.Where(static o => o.AdapterStatus != ElmResponseStatus.Ok)
                .Select(static o => (o.Operation.WireCommand, o.AdapterStatus)),
                Is.EqualTo(new[] { ("0906", ElmResponseStatus.NoData), ("090A", ElmResponseStatus.NoData) }));
            Assert.That(seen.Count(o => o.Operation.WireCommand == "010C"), Is.EqualTo(11));
            Assert.That(seen.Count(o => o.Operation.WireCommand == "0105"), Is.EqualTo(4), "Coolant temperature is asked every third round.");
            Assert.That(seen.Any(o => o.Operation.WireCommand == "0123"), Is.False);

            ElmAcquisitionObservation coolant = seen.First(o => o.Operation.WireCommand == "0105");
            Assert.That(coolant.SourceEcu, Is.EqualTo(engine));
            Assert.That(coolant.Measurement!.Value!.Value.Mantissa * Math.Pow(10, coolant.Measurement.Value.Value.ScaleExponent), Is.EqualTo(90));

            ElmAcquisitionObservation[] stored = [.. seen.Where(o => o.Operation.WireCommand == "03")];
            Assert.That(stored.Single(o => o.SourceEcu == engine).Dtcs.Select(d => d.DisplayCode),
                Is.EqualTo(Enumerable.Range(1, 12).Select(i => $"P03{i:X2}")));
            Assert.That(stored.Single(o => o.SourceEcu == gearbox).Dtcs, Is.Empty);
            Assert.That(seen.Count(o => o.Operation.ExpectedService == 0x02), Is.EqualTo(5), "Four as before, plus the one extra value the car says it kept.");
        });

        SessionInspectionSnapshot saved = await new SqliteSessionStore(bench.Workspace).InspectAsync("car-test");
        Assert.Multiple(() =>
        {
            Assert.That(saved.Provenance.Origin, Is.EqualTo(EvidenceOrigin.Physical));
            Assert.That(saved.Provenance.AcquisitionMethod, Is.EqualTo(AcquisitionMethod.LiveAdapter));
            Assert.That(saved.Provenance.Verification, Is.EqualTo(ProvenanceVerification.Unverified));
            Assert.That(saved.Provenance.ScenarioId, Is.EqualTo($"bench-pretend-{carId}"));
            Assert.That(saved.Provenance.GeneratorId, Is.Null);
        });
    }

    [TestCase("lexus-is250-2011", "7E8", Category = "Slow")]
    [TestCase("honda-crv-2015", "18DAF110", Category = "Slow")]
    [Category("Slow")]
    public async Task ShowsMisfiresPerCylinderCalibrationAndOxygenSensorsFromTheSavedRecording(string carId, string engine)
    {
        CarProfile car = CarProfile.All.Single(c => c.Id == carId);
        string[] arguments = car == CarProfile.HondaCrV ? [.. Permitted, "--honda"] : Permitted;
        using PretendCarBench bench = new PretendCarBench(arguments).Grant(OpenScope.BenchPretendCar);
        await using ElmAcquisitionSession session = NewSession(car);
        await session.ConnectAsync(OpenBench(bench));

        (RecordingResult result, List<ElmAcquisitionObservation> seen) = await RecordAsync(session, bench, 1, "0114", "0124", "015E");
        await using var reader = await new SqliteSessionStore(bench.Workspace).OpenTerminalSnapshotAsync("car-test");
        DiagnosticInvestigationReport report = await DiagnosticSessionReplay.InvestigateSessionAsync(reader);
        ImmutableArray<DiagnosticSensorCatalogRow> rows = DiagnosticSensorCatalogBuilder.Build(report);

        Assert.Multiple(() =>
        {
            Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete), string.Join(",", result.CompletenessReasons));
            Assert.That(report.MalformedResponses, Is.Empty);
            Assert.That(seen.Single(o => o.Operation.WireCommand == "0114").Measurement!.Unit, Is.EqualTo("V"));
            Assert.That(seen.Single(o => o.Operation.WireCommand == "0124").Measurement!.Unit, Is.EqualTo("lambda"));
            Assert.That(rows.Single(r => r.DisplayName == "Misfires, cylinder 1 (this or last drive)").ValueDisplay, Is.EqualTo("7"));
            Assert.That(rows.Single(r => r.DisplayName == "Misfires, cylinder 2 (this or last drive)").ValueDisplay, Is.EqualTo("0"));
            Assert.That(rows.Any(r => r.DisplayName.StartsWith("Misfires, cylinder 5", StringComparison.Ordinal)), Is.False, "Never asked: the car did not list it.");
            Assert.That(rows.Single(r => r.ServiceId == 0x09).ValueDisplay, Is.EqualTo("PRETEND-CAL-0001"));
            Assert.That(rows.Count(r => r.ParameterId == 0x14 && r.ServiceId == 0x01 && r.SourceEcu == engine), Is.EqualTo(1));
        });
    }

    [Test]
    [Category("Slow")]
    public async Task LongFaultListWithoutFlowControlIsReportedAsDamagedNeverAsNoFaults()
    {
        using PretendCarBench bench = new PretendCarBench("--active", "--codes", "12").Grant(OpenScope.BenchPretendCar);
        await using ElmAcquisitionSession session = NewSession(CarProfile.LexusIs250);
        await session.ConnectAsync(OpenBench(bench));
        (_, List<ElmAcquisitionObservation> seen) = await RecordAsync(session, bench, 1, "010C");

        ElmAcquisitionObservation stored = seen.Single(o => o.Operation.WireCommand == "03");
        Assert.That(stored.AdapterStatus, Is.EqualTo(ElmResponseStatus.Malformed));
        Assert.That(stored.ErrorDetail, Does.Contain("TruncatedMultiFrame"));
    }

    [TestCase(new[] { "--flow" }, "listen only")]
    [TestCase(new[] { "--active", "--disarmed" }, "ARM switch is off")]
    [TestCase(new[] { "--active", "--fault", "silent" }, "No module in the car answered")]
    [TestCase(new[] { "--active", "--honda" }, "CAN controller did not start")]
    [Category("Slow")]
    public async Task ConnectFailsWithAPlainReason(string[] arguments, string expected)
    {
        using PretendCarBench bench = new PretendCarBench(arguments).Grant(OpenScope.BenchPretendCar);
        await using ElmAcquisitionSession session = NewSession(CarProfile.LexusIs250);
        InvalidOperationException? error = Assert.ThrowsAsync<InvalidOperationException>(() => session.ConnectAsync(OpenBench(bench)));
        Assert.That(error!.Message, Does.Contain(expected));
        Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Faulted));
        Assert.That(bench.Board, Is.Null, "The port must be closed again.");
    }

    [Test]
    public async Task ABoardThatIsNotOurReaderIsRefused()
    {
        await using var session = NewSession(CarProfile.LexusIs250);
        InvalidOperationException? error = Assert.ThrowsAsync<InvalidOperationException>(
            () => session.ConnectAsync(new FixedReplyTransport("ELM327 v1.5\r\r>")));
        Assert.That(error!.Message, Does.Contain("not an OpenVehicleLab car reader"));

        error = Assert.ThrowsAsync<InvalidOperationException>(
            () => session.ConnectAsync(new FixedReplyTransport("OVL-CAR-READER 1 TABLE 00000000 ACTIVE 1 FLOW 1\r\r>")));
        Assert.That(error!.Message, Does.Contain("different list of approved requests"));
    }

    [Test]
    [Category("Slow")]
    public async Task ABoardThatSaysNothingIsProbablyTheListener()
    {
        await using var session = NewSession(CarProfile.LexusIs250);
        InvalidOperationException? error = Assert.ThrowsAsync<InvalidOperationException>(
            () => session.ConnectAsync(new SilentTransport()));
        Assert.That(error!.Message, Does.Contain("listen-only board does not answer here"));
    }

    private sealed class SilentTransport : IElmTextTransport
    {
        public ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public async ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Test]
    [Category("Slow")]
    public async Task LosingTheBoardEndsTheRecordingAsFailedAndKeepsWhatWasRead()
    {
        using PretendCarBench bench = new PretendCarBench(Permitted).Grant(OpenScope.BenchPretendCar);
        await using ElmAcquisitionSession session = NewSession(CarProfile.LexusIs250);
        await session.ConnectAsync(OpenBench(bench));

        int rounds = 0;
        await using ElmObservationSource source = session.CreateRecordingSource(
            [Op("010C")],
            TimeSpan.Zero,
            1000,
            o =>
            {
                if (o.Operation.WireCommand == "010C" && ++rounds == 3)
                {
                    bench.StopBoard();
                }
            });
        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source, new SqliteSessionStore(bench.Workspace), RecordingOptions.Default, "car-test", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.OperationalOutcome, Is.Not.EqualTo(OperationalOutcome.StoppedNormally));
            Assert.That(result.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete));
            Assert.That(result.CommittedObservationCount, Is.GreaterThan(3));
            Assert.That(session.State, Is.EqualTo(ElmAcquisitionState.Faulted));
        });
    }

    [Test]
    public void ThePortStaysClosedWithoutTheExactPermission()
    {
        using var bench = new PretendCarBench(Permitted);
        TimeSpan duration = TimeSpan.FromMinutes(30);

        void ExpectRefused(CarReaderTarget target, ClosedPolicyHostConfig config, TimeSpan time) =>
            Assert.Throws<OpenRefusedException>(() => CarReaderTransport.Open(config, target, bench.Endpoint, time));

        ExpectRefused(CarReaderTarget.Car, bench.Config, duration);                  // no file at all
        bench.Grant(OpenScope.BenchPretendCar);
        ExpectRefused(CarReaderTarget.Car, bench.Config, duration);                  // desk permission is not car permission
        bench.Grant(OpenScope.G1CanListenOnly);
        ExpectRefused(CarReaderTarget.Car, bench.Config, duration);                  // listen permission is not read permission
        bench.Grant(OpenScope.G3CarRead, buildId: "another-build");
        ExpectRefused(CarReaderTarget.Car, bench.Config, duration);
        bench.Grant(OpenScope.G3CarRead);
        ExpectRefused(CarReaderTarget.BenchPretendCar, bench.Config, duration);
        ExpectRefused(CarReaderTarget.Car, bench.Config, TimeSpan.FromHours(3));     // longer than the permission
        ExpectRefused(
            CarReaderTarget.Car,
            bench.Config with { CompositionMode = ClosedPolicyCompositionMode.ApprovedBench },
            duration);                                                               // the desk build can never open a car
        Assert.That(bench.OpenCount, Is.Zero);

        ClosedPolicyOpenResult passive = ClosedPolicyAcquisitionHost.TryOpenRevalidated(
            bench.Config, OpenScope.G1CanListenOnly, bench.Endpoint, duration);
        Assert.That(passive.IsAllowed, Is.False, "The car build must not open the passive scope.");
    }

    [Test]
    public async Task TheLinkCarriesOnlyApprovedCommandsAndStopsAtItsTimeLimit()
    {
        using PretendCarBench bench = new PretendCarBench(Permitted).Grant(OpenScope.BenchPretendCar);
        await using CarReaderTransport link = OpenBench(bench);
        foreach (string command in new[] { "04\r", "ATSH7E0\r", "0902\r", "" })
        {
            Assert.ThrowsAsync<InvalidOperationException>(async () => await link.WriteCommandAsync(command, CancellationToken.None));
        }

        await link.WriteCommandAsync("ATZ\r", CancellationToken.None);
        bench.Now = bench.Now.AddMinutes(30);
        Assert.ThrowsAsync<IOException>(async () => await link.WriteCommandAsync("ATZ\r", CancellationToken.None));
    }

    [Test]
    public void EverythingTheAppCanAskACarIsInTheFirmwareTable()
    {
        ElmApprovedOperation[] asked = [.. ElmOperationPolicy.AllAllowedOperations.Where(static o => !o.IsAdapterConfig)];
        Assert.That(asked.Select(static o => o.WireCommand), Is.EquivalentTo(CarReadTable.Entries.Select(static e => e.RequestHex)));
    }

    [Test]
    public void ABlockedCarCannotBeConnected()
    {
        Assert.Throws<InvalidOperationException>(() => ElmConnectionProfile.CreateCarReader(CarProfile.HondaCivic, CarReaderTarget.Car));
        Assert.That(
            ElmConnectionProfile.CreateCarReader(CarProfile.LexusIs250, CarReaderTarget.Car).InitializationSequence,
            Does.Not.Contain(ElmOperationPolicy.AtAutoProtocol));
    }

    private sealed class FixedReplyTransport(string reply) : IElmTextTransport
    {
        public ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken) => ValueTask.FromResult<string?>(reply);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
