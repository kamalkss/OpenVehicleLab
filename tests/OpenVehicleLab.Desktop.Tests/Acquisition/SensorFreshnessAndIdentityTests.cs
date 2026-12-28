using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.Acquisition;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Tests.Acquisition;

[TestFixture]
public sealed class SensorFreshnessAndIdentityTests
{
    private const long FakeTickFreq = 1_000_000L; // 1 tick = 1 microsecond
    private static readonly object WpfHostLock = new();
    private static Dispatcher? s_wpfDispatcher;
    private static readonly double[] Expected7E8RpmTrace = [1000.0, 1500.0];
    private static readonly double[] Expected7E9RpmTrace = [2200.0, 2600.0];
    private static readonly string[] ExpectedDualEcuIds = ["7E8", "7E9"];
    private static readonly double[] ExpectedSta7E8Trace = [1000.0, 1125.0];
    private static readonly double[] ExpectedSta7E9Trace = [2000.0, 2125.0];
    private static readonly double[] ExpectedInvalidRunBefore = [1000.0, 1200.0];
    private static readonly double[] ExpectedInvalidRunAfter = [1400.0, 1500.0];
    private static readonly double[] ExpectedZeroSpeedTrace = [0.0, 0.0];
    private static readonly double[] ExpectedMissingRunBefore = [800.0, 850.0];
    private static readonly double[] ExpectedMissingRunAfter = [920.0, 940.0];
    private static readonly int[] ExpectedDiscontinuitySegments = [1, 2];
    private static readonly double[] ExpectedDiscontinuityRun1 = [1000.0, 1200.0];
    private static readonly double[] ExpectedDiscontinuityRun2 = [1500.0, 1600.0];

    private static ElmApprovedOperation RpmOp =>
        ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C");

    private static ElmApprovedOperation CoolantOp =>
        ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "0105");

    private static ElmApprovedOperation SpeedOp =>
        ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010D");

    [Test]
    public void TwoSensorsWithDifferentFrequenciesIsolatePerChannelAgeAndKeepSeparateGlobalHeartbeat()
    {
        long nowTicks = 0;
        DateTimeOffset wallTime = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        var tracker = new ChannelFreshnessTracker(
            "sim-run-1",
            monotonicTickProvider: () => nowTicks,
            monotonicTickFrequencyHz: FakeTickFreq,
            utcNowProvider: () => wallTime);

        MeasurementChannelKey rpmKey = MeasurementChannelKey.FromOperation(RpmOp, "7E8", "sim-run-1");
        MeasurementChannelKey coolantKey = MeasurementChannelKey.FromOperation(CoolantOp, "7E8", "sim-run-1");

        // t = 0s: RPM arrives
        tracker.RecordObservation(rpmKey, CreateValidObservation(RpmOp, "7E8", 1800, 0, "rpm", 0L, wallTime));

        // t = 4s: Coolant arrives (RPM does NOT arrive)
        nowTicks = 4_000_000L;
        wallTime = wallTime.AddSeconds(4);
        tracker.RecordObservation(coolantKey, CreateValidObservation(CoolantOp, "7E8", 88, 0, "°C", 4_000_000L, wallTime));

        // t = 5s: Also simulate a 1-hour backward wall-clock jump to prove monotonic host clock immunity
        nowTicks = 5_000_000L;
        DateTimeOffset jumpedWall = wallTime.AddHours(-1);
        wallTime = jumpedWall;

        ChannelFreshnessSnapshot? rpmSnap = tracker.GetChannelSnapshot(rpmKey);
        ChannelFreshnessSnapshot? coolantSnap = tracker.GetChannelSnapshot(coolantKey);
        TimeSpan? globalHeartbeatAge = tracker.GetGlobalHeartbeatAge();

        Assert.That(rpmSnap, Is.Not.Null);
        Assert.That(coolantSnap, Is.Not.Null);
        Assert.That(rpmSnap!.Age, Is.EqualTo(TimeSpan.FromSeconds(5)));
        Assert.That(rpmSnap.AgeDisplayText, Is.EqualTo("Age: 5.0 s"));
        Assert.That(coolantSnap!.Age, Is.EqualTo(TimeSpan.FromSeconds(1)));
        Assert.That(coolantSnap.AgeDisplayText, Is.EqualTo("Age: 1.0 s"));
        Assert.That(globalHeartbeatAge, Is.EqualTo(TimeSpan.FromSeconds(1)));
        Assert.That(rpmSnap.GlobalStreamHeartbeatAge, Is.EqualTo(TimeSpan.FromSeconds(1)));
    }

    /// <summary>The graph holds the last 120 values. The lowest and the highest are from the whole reading.</summary>
    [Test]
    public void LowestAndHighestAreKeptLongerThanTheGraph()
    {
        var tracker = new ChannelFreshnessTracker("sim-long");
        MeasurementChannelKey key = MeasurementChannelKey.FromOperation(RpmOp, "7E8", "sim-long");
        for (int i = 0; i < 300; i++)
        {
            long rpm = i switch { 0 => 650, 1 => 4000, _ => 800 };
            tracker.RecordObservation(key, CreateValidObservation(RpmOp, "7E8", rpm, 0, "rpm", i * 1000L));
        }

        ChannelFreshnessSnapshot snapshot = tracker.GetChannelSnapshot(key)!;
        Assert.That(tracker.GetBufferedSamples(key), Has.Length.LessThan(300));
        Assert.That((snapshot.LowestValue, snapshot.HighestValue), Is.EqualTo(((FixedPointValue?)new FixedPointValue(650, 0), (FixedPointValue?)new FixedPointValue(4000, 0))));
    }

    [Test]
    public void MultipleEcusRespondingToSameOperationProduceSeparateKeysAndSeparateTraces()
    {
        long nowTicks = 0;
        var tracker = new ChannelFreshnessTracker("sim-multi-ecu", monotonicTickProvider: () => nowTicks, monotonicTickFrequencyHz: FakeTickFreq);

        MeasurementChannelKey key7E8 = MeasurementChannelKey.FromOperation(RpmOp, "7E8", "sim-multi-ecu");
        MeasurementChannelKey key7E9 = MeasurementChannelKey.FromOperation(RpmOp, "7E9", "sim-multi-ecu");
        MeasurementChannelKey keyCase = MeasurementChannelKey.FromOperation(RpmOp, " 7e8 ", "sim-multi-ecu");

        Assert.That(key7E8, Is.Not.EqualTo(key7E9));
        Assert.That(key7E8, Is.EqualTo(keyCase));
        Assert.That(key7E8.GetHashCode(), Is.EqualTo(keyCase.GetHashCode()));

        tracker.RecordObservation(CreateValidObservation(RpmOp, "7E8", 1000, 0, "rpm", 1_000_000L));
        nowTicks = 500_000L;
        tracker.RecordObservation(CreateValidObservation(RpmOp, "7E9", 2200, 0, "rpm", 1_500_000L));
        nowTicks = 1_000_000L;
        tracker.RecordObservation(CreateValidObservation(RpmOp, "7E8", 1500, 0, "rpm", 2_000_000L));
        nowTicks = 1_500_000L;
        tracker.RecordObservation(CreateValidObservation(RpmOp, "7E9", 2600, 0, "rpm", 2_500_000L));

        Assert.That(tracker.TrackedChannelCount, Is.EqualTo(2));

        ChannelFreshnessSnapshot snap7E8 = tracker.GetChannelSnapshot(key7E8)!;
        ChannelFreshnessSnapshot snap7E9 = tracker.GetChannelSnapshot(key7E9)!;
        Assert.That(snap7E8.ResponderEcu, Is.EqualTo("7E8"));
        Assert.That(snap7E8.LatestValue, Is.EqualTo(new FixedPointValue(1500, 0)));
        Assert.That(snap7E8.Age, Is.EqualTo(TimeSpan.FromSeconds(0.5)));
        Assert.That(snap7E9.ResponderEcu, Is.EqualTo("7E9"));
        Assert.That(snap7E9.LatestValue, Is.EqualTo(new FixedPointValue(2600, 0)));
        Assert.That(snap7E9.Age, Is.EqualTo(TimeSpan.Zero));

        SignalChartProjection chart7E8 = LiveChannelChartBuilder.Build(tracker, key7E8);
        SignalChartProjection chart7E9 = LiveChannelChartBuilder.Build(tracker, key7E9);

        Assert.That(chart7E8.SourceEcu, Is.EqualTo("7E8"));
        Assert.That(chart7E8.SegmentRuns, Has.Length.EqualTo(1));
        Assert.That(chart7E8.SegmentRuns[0].Points.Select(static p => p.Value).ToArray(), Is.EqualTo(Expected7E8RpmTrace));

        Assert.That(chart7E9.SourceEcu, Is.EqualTo("7E9"));
        Assert.That(chart7E9.SegmentRuns, Has.Length.EqualTo(1));
        Assert.That(chart7E9.SegmentRuns[0].Points.Select(static p => p.Value).ToArray(), Is.EqualTo(Expected7E9RpmTrace));
    }

    [Test]
    public void AnonymousRespondersNormalizeToExplicitUnknownResponderAndStayIsolatedFromNamedEcus()
    {
        MeasurementChannelKey nullKey = MeasurementChannelKey.FromOperation(RpmOp, null, "sim-anon");
        MeasurementChannelKey emptyKey = MeasurementChannelKey.FromOperation(RpmOp, string.Empty, "sim-anon");
        MeasurementChannelKey whitespaceKey = MeasurementChannelKey.FromOperation(RpmOp, "   \t  ", "sim-anon");
        MeasurementChannelKey namedKey = MeasurementChannelKey.FromOperation(RpmOp, "7E8", "sim-anon");

        Assert.That(nullKey.ResponderEcu, Is.EqualTo(MeasurementChannelKey.UnknownResponder));
        Assert.That(nullKey.ResponderEcu, Is.EqualTo("(unknown ECU)"));
        Assert.That(nullKey.IsUnknownResponder, Is.True);
        Assert.That(emptyKey, Is.EqualTo(nullKey));
        Assert.That(whitespaceKey, Is.EqualTo(nullKey));
        Assert.That(namedKey.IsUnknownResponder, Is.False);
        Assert.That(namedKey, Is.Not.EqualTo(nullKey));

        var tracker = new ChannelFreshnessTracker("sim-anon");
        tracker.RecordObservation(CreateValidObservation(RpmOp, null, 750, 0, "rpm", 100_000L));
        tracker.RecordObservation(CreateValidObservation(RpmOp, "7E8", 900, 0, "rpm", 200_000L));

        Assert.That(tracker.TrackedChannelCount, Is.EqualTo(2));
        Assert.That(tracker.GetChannelSnapshot(nullKey)!.LatestValue, Is.EqualTo(new FixedPointValue(750, 0)));
        Assert.That(tracker.GetChannelSnapshot(namedKey)!.LatestValue, Is.EqualTo(new FixedPointValue(900, 0)));
    }

    [Test]
    public void InvalidReadingsPreserveInvalidValidityAndNeverCoerceToZero()
    {
        var tracker = new ChannelFreshnessTracker("sim-invalid");
        MeasurementChannelKey key = MeasurementChannelKey.FromOperation(RpmOp, "7E8", "sim-invalid");

        tracker.RecordObservation(key, CreateValidObservation(RpmOp, "7E8", 1000, 0, "rpm", 1_000_000L));
        tracker.RecordObservation(key, CreateValidObservation(RpmOp, "7E8", 1200, 0, "rpm", 2_000_000L));

        ElmAcquisitionObservation invalidObs = new(
            RpmOp,
            DateTimeOffset.UtcNow,
            3_000_000L,
            "7E8",
            new DecodedDiagnosticMeasurement(
                "obd.engine_speed",
                DiagnosticEntityKind.EcuCalculatedMeasurement,
                "7E8",
                0x01,
                0x0C,
                null,
                CapabilityAvailability.Unknown,
                SampleValidity.Invalid,
                "rpm",
                Value: null,
                "7E803410CZZ",
                "OVL",
                "1.0",
                "1.0",
                "Malformed hex payload"),
            [],
            ElmResponseStatus.Malformed,
            DiagnosticQueryOutcome.MalformedResponse,
            "7E8 03 41 0C ZZ",
            IsDurablyConfirmed: false,
            "Malformed hex payload");

        ChannelFreshnessSnapshot snap = tracker.RecordObservation(key, invalidObs);
        Assert.That(snap.LatestValidity, Is.EqualTo(SampleValidity.Invalid));
        Assert.That(snap.LatestQueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.MalformedResponse));
        Assert.That(snap.LatestValue, Is.Null);
        Assert.That(snap.ValueDisplayText, Does.Not.EqualTo("0"));
        Assert.That(snap.ValueDisplayText, Does.Not.Contain("0 rpm"));
        Assert.That(snap.ValueDisplayText, Does.Contain("invalid"));

        tracker.RecordObservation(key, CreateValidObservation(RpmOp, "7E8", 1400, 0, "rpm", 4_000_000L));
        tracker.RecordObservation(key, CreateValidObservation(RpmOp, "7E8", 1500, 0, "rpm", 5_000_000L));

        SignalChartProjection chart = LiveChannelChartBuilder.Build(tracker, key);
        Assert.That(chart.TotalValidPoints, Is.EqualTo(4));
        Assert.That(chart.SegmentRuns, Has.Length.EqualTo(2));
        Assert.That(chart.InvalidMarkers, Has.Length.EqualTo(1));
        Assert.That(chart.SegmentRuns[0].Points.Select(static p => p.Value).ToArray(), Is.EqualTo(ExpectedInvalidRunBefore));
        Assert.That(chart.SegmentRuns[1].Points.Select(static p => p.Value).ToArray(), Is.EqualTo(ExpectedInvalidRunAfter));
    }

    [Test]
    public void UnsupportedReadingsPreserveUnsupportedOutcomeAndNeverCoerceToZero()
    {
        var tracker = new ChannelFreshnessTracker("sim-unsupported");
        MeasurementChannelKey key = MeasurementChannelKey.FromOperation(CoolantOp, "7E8", "sim-unsupported");

        ElmAcquisitionObservation unsupportedObs = new(
            CoolantOp,
            DateTimeOffset.UtcNow,
            1_000_000L,
            "7E8",
            new DecodedDiagnosticMeasurement(
                "obd.coolant_temp",
                DiagnosticEntityKind.EcuCalculatedMeasurement,
                "7E8",
                0x01,
                0x05,
                null,
                CapabilityAvailability.Unsupported,
                SampleValidity.Missing,
                "°C",
                Value: null,
                "7E8037F0112",
                "OVL",
                "1.0",
                "1.0",
                "NRC 0x12 sub-function not supported",
                DiagnosticQueryOutcome.UnsupportedOperation),
            [],
            ElmResponseStatus.Ok,
            DiagnosticQueryOutcome.UnsupportedOperation,
            "7E8 03 7F 01 12",
            IsDurablyConfirmed: false,
            "NRC 0x12 sub-function not supported");

        ChannelFreshnessSnapshot snap = tracker.RecordObservation(key, unsupportedObs);
        Assert.That(snap.LatestQueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.UnsupportedOperation));
        Assert.That(snap.LatestAvailability, Is.EqualTo(CapabilityAvailability.Unsupported));
        Assert.That(snap.LatestValidity, Is.EqualTo(SampleValidity.Missing));
        Assert.That(snap.LatestValue, Is.Null);
        Assert.That(snap.ValueDisplayText, Is.EqualTo("(unsupported)"));

        SignalChartProjection chart = LiveChannelChartBuilder.Build(tracker, key);
        Assert.That(chart.TotalValidPoints, Is.EqualTo(0));
        Assert.That(chart.SegmentRuns, Is.Empty);
        Assert.That(chart.InvalidMarkers, Has.Length.EqualTo(1));
        Assert.That(chart.EmptyReason, Is.Not.Null.And.Not.Empty);
    }

    [Test]
    public void ValidNumericZeroIsPreservedCleanlyInSnapshotAndChart()
    {
        var tracker = new ChannelFreshnessTracker("sim-zero");
        MeasurementChannelKey speedKey = MeasurementChannelKey.FromOperation(SpeedOp, "7E8", "sim-zero");

        tracker.RecordObservation(speedKey, CreateValidObservation(SpeedOp, "7E8", 0, 0, "km/h", 1_000_000L));
        ChannelFreshnessSnapshot snap = tracker.RecordObservation(speedKey, CreateValidObservation(SpeedOp, "7E8", 0, 0, "km/h", 2_000_000L));

        Assert.That(snap.LatestValidity, Is.EqualTo(SampleValidity.Valid));
        Assert.That(snap.LatestValue, Is.EqualTo(new FixedPointValue(0, 0)));
        Assert.That(snap.ValueDisplayText, Is.EqualTo("0 km/h"));

        SignalChartProjection chart = LiveChannelChartBuilder.Build(tracker, speedKey);
        Assert.That(chart.EmptyReason, Is.Null);
        Assert.That(chart.TotalValidPoints, Is.EqualTo(2));
        Assert.That(chart.SegmentRuns, Has.Length.EqualTo(1));
        Assert.That(chart.SegmentRuns[0].Points.Select(static p => p.Value).ToArray(), Is.EqualTo(ExpectedZeroSpeedTrace));
    }

    [Test]
    public void MissingObservationsNoResponseAndTimeoutPreserveDistinctionAndBreakChartRuns()
    {
        var tracker = new ChannelFreshnessTracker("sim-missing");
        MeasurementChannelKey key = MeasurementChannelKey.FromOperation(RpmOp, MeasurementChannelKey.UnknownResponder, "sim-missing");

        tracker.RecordObservation(key, CreateValidObservation(RpmOp, null, 800, 0, "rpm", 1_000_000L));
        tracker.RecordObservation(key, CreateValidObservation(RpmOp, null, 850, 0, "rpm", 2_000_000L));

        ChannelFreshnessSnapshot noRespSnap = tracker.RecordObservation(key, new ElmAcquisitionObservation(
            RpmOp,
            DateTimeOffset.UtcNow,
            3_000_000L,
            SourceEcu: null,
            Measurement: null,
            Dtcs: [],
            ElmResponseStatus.NoData,
            DiagnosticQueryOutcome.NoResponse,
            "NO DATA",
            IsDurablyConfirmed: false,
            "Adapter reported NO DATA"));

        Assert.That(noRespSnap.LatestValidity, Is.EqualTo(SampleValidity.Missing));
        Assert.That(noRespSnap.LatestQueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.NoResponse));
        Assert.That(noRespSnap.LatestValue, Is.Null);
        Assert.That(noRespSnap.ValueDisplayText, Is.EqualTo("(no response)"));

        ChannelFreshnessSnapshot timeoutSnap = tracker.RecordObservation(key, new ElmAcquisitionObservation(
            RpmOp,
            DateTimeOffset.UtcNow,
            4_000_000L,
            SourceEcu: null,
            Measurement: null,
            Dtcs: [],
            ElmResponseStatus.Timeout,
            DiagnosticQueryOutcome.Timeout,
            string.Empty,
            IsDurablyConfirmed: false,
            "Timed out waiting for prompt"));

        Assert.That(timeoutSnap.LatestValidity, Is.EqualTo(SampleValidity.Timeout));
        Assert.That(timeoutSnap.LatestQueryOutcome, Is.EqualTo(DiagnosticQueryOutcome.Timeout));
        Assert.That(timeoutSnap.LatestValue, Is.Null);
        Assert.That(timeoutSnap.ValueDisplayText, Is.EqualTo("(timeout)"));

        tracker.RecordObservation(key, CreateValidObservation(RpmOp, null, 920, 0, "rpm", 5_000_000L));
        tracker.RecordObservation(key, CreateValidObservation(RpmOp, null, 940, 0, "rpm", 6_000_000L));

        SignalChartProjection chart = LiveChannelChartBuilder.Build(tracker, key);
        Assert.That(chart.TotalValidPoints, Is.EqualTo(4));
        Assert.That(chart.InvalidMarkers, Has.Length.EqualTo(2));
        Assert.That(chart.SegmentRuns, Has.Length.EqualTo(2));
        Assert.That(chart.SegmentRuns[0].Points.Select(static p => p.Value).ToArray(), Is.EqualTo(ExpectedMissingRunBefore));
        Assert.That(chart.SegmentRuns[1].Points.Select(static p => p.Value).ToArray(), Is.EqualTo(ExpectedMissingRunAfter));
    }

    [Test]
    public void EmptySearchFilterAndNullSelectionClearStaleDetailAndChart()
    {
        var tracker = new ChannelFreshnessTracker("sim-filter");
        MeasurementChannelKey rpmKey = MeasurementChannelKey.FromOperation(RpmOp, "7E8", "sim-filter");

        tracker.RecordObservation(rpmKey, CreateValidObservation(RpmOp, "7E8", 1500, 0, "rpm", 1_000_000L));
        tracker.RecordObservation(rpmKey, CreateValidObservation(RpmOp, "7E8", 1600, 0, "rpm", 2_000_000L));
        tracker.SetSelectedChannel(rpmKey);

        Assert.That(tracker.GetSelectedChannelSnapshot()?.LatestValue, Is.EqualTo(new FixedPointValue(1600, 0)));

        // Empty search results MUST clear selection so no stale reading or chart lingers.
        MeasurementChannelKey? afterEmptyFilter = tracker.ApplyVisibleFilter([]);
        Assert.That(afterEmptyFilter, Is.Null);
        Assert.That(tracker.SelectedChannelKey, Is.Null);
        Assert.That(tracker.GetSelectedChannelSnapshot(), Is.Null);

        SignalChartProjection clearedChart = LiveChannelChartBuilder.Build(tracker, tracker.SelectedChannelKey);
        Assert.That(clearedChart.SignalId, Is.EqualTo("unknown"));
        Assert.That(clearedChart.TotalValidPoints, Is.EqualTo(0));
        Assert.That(clearedChart.SegmentRuns, Is.Empty);
        Assert.That(clearedChart.EmptyReason, Is.Not.Null.And.Not.Empty);

        // Re-select then explicitly clear with null
        tracker.SetSelectedChannel(rpmKey);
        Assert.That(tracker.GetSelectedChannelSnapshot(), Is.Not.Null);
        tracker.SetSelectedChannel(null);
        Assert.That(tracker.SelectedChannelKey, Is.Null);
        Assert.That(tracker.GetSelectedChannelSnapshot(), Is.Null);
    }

    [Test]
    public void SensorSwitchingShowsExactSelectedChannelEcuDetailsAndIndependentAge()
    {
        long nowTicks = 1_000_000L;
        var tracker = new ChannelFreshnessTracker("sim-switch", monotonicTickProvider: () => nowTicks, monotonicTickFrequencyHz: FakeTickFreq);

        MeasurementChannelKey rpm7E8 = MeasurementChannelKey.FromOperation(RpmOp, "7E8", "sim-switch");
        MeasurementChannelKey coolant7E8 = MeasurementChannelKey.FromOperation(CoolantOp, "7E8", "sim-switch");
        MeasurementChannelKey rpm7E9 = MeasurementChannelKey.FromOperation(RpmOp, "7E9", "sim-switch");

        tracker.RecordObservation(rpm7E8, CreateValidObservation(RpmOp, "7E8", 2400, 0, "rpm", 1_000_000L));

        nowTicks = 3_000_000L;
        tracker.RecordObservation(coolant7E8, CreateValidObservation(CoolantOp, "7E8", 90, 0, "°C", 3_000_000L));

        nowTicks = 4_000_000L;
        tracker.RecordObservation(rpm7E9, CreateValidObservation(RpmOp, "7E9", 1200, 0, "rpm", 4_000_000L));

        nowTicks = 5_000_000L;

        tracker.SetSelectedChannel(rpm7E8);
        ChannelFreshnessSnapshot s1 = tracker.GetSelectedChannelSnapshot()!;
        Assert.That(s1.ResponderEcu, Is.EqualTo("7E8"));
        Assert.That(s1.ValueDisplayText, Is.EqualTo("2400 rpm"));
        Assert.That(s1.Age, Is.EqualTo(TimeSpan.FromSeconds(4)));

        tracker.SetSelectedChannel(rpm7E9);
        ChannelFreshnessSnapshot s2 = tracker.GetSelectedChannelSnapshot()!;
        Assert.That(s2.ResponderEcu, Is.EqualTo("7E9"));
        Assert.That(s2.ValueDisplayText, Is.EqualTo("1200 rpm"));
        Assert.That(s2.Age, Is.EqualTo(TimeSpan.FromSeconds(1)));

        tracker.SetSelectedChannel(coolant7E8);
        ChannelFreshnessSnapshot s3 = tracker.GetSelectedChannelSnapshot()!;
        Assert.That(s3.ResponderEcu, Is.EqualTo("7E8"));
        Assert.That(s3.ValueDisplayText, Is.EqualTo("90 °C"));
        Assert.That(s3.Age, Is.EqualTo(TimeSpan.FromSeconds(2)));
    }

    [Test]
    public void AcquisitionRestartClearsPriorHistoriesAgesErrorsAndIsolatesContext()
    {
        long nowTicks = 0L;
        var tracker = new ChannelFreshnessTracker("session-1", monotonicTickProvider: () => nowTicks, monotonicTickFrequencyHz: FakeTickFreq);

        MeasurementChannelKey rpmSession1 = MeasurementChannelKey.FromOperation(RpmOp, "7E8", "session-1");
        tracker.RecordObservation(rpmSession1, CreateValidObservation(RpmOp, "7E8", 2000, 0, "rpm", 1_000_000L));
        tracker.RecordObservation(rpmSession1, CreateValidObservation(RpmOp, "7E8", 1800, 0, "rpm", 500_000L)); // discontinuity in session-1
        tracker.SetSelectedChannel(rpmSession1);
        tracker.MarkAcquisitionStopped();

        nowTicks = 10_000_000L;
        tracker.ResetForNewSession("session-2");

        Assert.That(tracker.AcquisitionContext, Is.EqualTo("session-2"));
        Assert.That(tracker.TrackedChannelCount, Is.EqualTo(0));
        Assert.That(tracker.TotalObservationsIngested, Is.EqualTo(0));
        Assert.That(tracker.HasGlobalHeartbeat, Is.False);
        Assert.That(tracker.GetGlobalHeartbeatAge(), Is.Null);
        Assert.That(tracker.IsAcquisitionStopped, Is.False);
        Assert.That(tracker.SelectedChannelKey, Is.Null);
        Assert.That(tracker.GetAllChannelSnapshots(), Is.Empty);
        Assert.That(tracker.GetChannelSnapshot(rpmSession1), Is.Null);
        Assert.That(LiveChannelChartBuilder.Build(tracker, rpmSession1).TotalValidPoints, Is.EqualTo(0));

        // Late callback with session-1 key cannot bleed into session-2
        ElmAcquisitionObservation lateObs = CreateValidObservation(RpmOp, "7E8", 9999, 0, "rpm", 2_000_000L);
        Assert.That(tracker.TryRecordObservation(rpmSession1, lateObs, out ChannelFreshnessSnapshot? ignored), Is.False);
        Assert.That(ignored, Is.Null);
        Assert.Throws<ArgumentException>(() => tracker.RecordObservation(rpmSession1, lateObs));

        MeasurementChannelKey rpmSession2 = MeasurementChannelKey.FromOperation(RpmOp, "7E8", "session-2");
        Assert.That(rpmSession2, Is.Not.EqualTo(rpmSession1));
        ChannelFreshnessSnapshot freshSnap = tracker.RecordObservation(rpmSession2, CreateValidObservation(RpmOp, "7E8", 720, 0, "rpm", 100_000L));
        Assert.That(freshSnap.HasClockDiscontinuity, Is.False);
        Assert.That(freshSnap.ClockSegmentId, Is.EqualTo(1));
        Assert.That(freshSnap.Age, Is.EqualTo(TimeSpan.Zero));
    }

    [Test]
    public void ClockDiscontinuitiesAreFlaggedAndChartRunsSplitCleanlyWithoutInterpolation()
    {
        var tracker = new ChannelFreshnessTracker("sim-clock-jump");
        MeasurementChannelKey key = MeasurementChannelKey.FromOperation(RpmOp, "7E8", "sim-clock-jump");

        tracker.RecordObservation(key, CreateValidObservation(RpmOp, "7E8", 1000, 0, "rpm", 1_000_000L));
        tracker.RecordObservation(key, CreateValidObservation(RpmOp, "7E8", 1200, 0, "rpm", 2_000_000L));
        // Backward device tick: 500_000 < 2_000_000
        tracker.RecordObservation(key, CreateValidObservation(RpmOp, "7E8", 1500, 0, "rpm", 500_000L));
        ChannelFreshnessSnapshot snap = tracker.RecordObservation(key, CreateValidObservation(RpmOp, "7E8", 1600, 0, "rpm", 1_500_000L));

        Assert.That(snap.HasClockDiscontinuity, Is.True);
        Assert.That(snap.DiscontinuityCount, Is.EqualTo(1));
        Assert.That(snap.ClockSegmentId, Is.EqualTo(2));
        Assert.That(snap.QualityDisplayText, Does.Contain("Clock discontinuity"));

        SignalChartProjection chart = LiveChannelChartBuilder.Build(tracker, key);
        Assert.That(chart.EmptyReason, Is.Null);
        Assert.That(chart.AvailableClockSegments.ToArray(), Is.EqualTo(ExpectedDiscontinuitySegments));
        Assert.That(chart.SelectedClockSegmentId, Is.EqualTo(2));
        Assert.That(chart.TimeAxisUnit, Does.StartWith("s"));
        Assert.That(chart.TimeAxisUnit, Does.Contain("discontinuity"));
        Assert.That(chart.SegmentRuns, Has.Length.EqualTo(2));
        Assert.That(chart.GapMarkers, Has.Length.EqualTo(1));
        Assert.That(chart.SegmentRuns[0].Points.Select(static p => p.Value).ToArray(), Is.EqualTo(ExpectedDiscontinuityRun1));
        Assert.That(chart.SegmentRuns[1].Points.Select(static p => p.Value).ToArray(), Is.EqualTo(ExpectedDiscontinuityRun2));
        Assert.That(
            chart.SegmentRuns[1].Points[0].TimeCoordinate,
            Is.GreaterThan(chart.SegmentRuns[0].Points[^1].TimeCoordinate));
    }

    [Test]
    public void StoppedAcquisitionMarksSampledChannelsStaleAndCapsRollingWindowAt120()
    {
        long nowTicks = 1_000_000L;
        var tracker = new ChannelFreshnessTracker("sim-stale", monotonicTickProvider: () => nowTicks, monotonicTickFrequencyHz: FakeTickFreq);
        MeasurementChannelKey key = MeasurementChannelKey.FromOperation(RpmOp, "7E8", "sim-stale");

        for (int i = 0; i < 150; i++)
        {
            nowTicks = (i + 1) * 100_000L;
            tracker.RecordObservation(key, CreateValidObservation(RpmOp, "7E8", 800 + i, 0, "rpm", (i + 1) * 100_000L));
        }

        // Stopped at t = 15.0s, read at t = 19.0s
        long lastSampleTicks = nowTicks;
        tracker.MarkAcquisitionStopped();
        nowTicks = lastSampleTicks + 4_000_000L;

        ChannelFreshnessSnapshot stoppedSnap = tracker.GetChannelSnapshot(key)!;
        Assert.That(stoppedSnap.IsStale, Is.True);
        Assert.That(stoppedSnap.Age, Is.EqualTo(TimeSpan.FromSeconds(4)));
        Assert.That(stoppedSnap.AgeDisplayText, Is.EqualTo("STALE (4.0 s)"));
        Assert.That(stoppedSnap.ValueDisplayText, Does.StartWith("STALE: "));
        Assert.That(stoppedSnap.ObservationCount, Is.EqualTo(150));
        Assert.That(stoppedSnap.RetainedSampleCount, Is.EqualTo(ChannelFreshnessTracker.RollingChartPointCap));

        SignalChartProjection chart = LiveChannelChartBuilder.Build(tracker, key);
        Assert.That(chart.TotalValidPoints, Is.EqualTo(120));
        Assert.That(chart.WasTruncated, Is.True);
        Assert.That(chart.SegmentRuns[0].Points[0].Value, Is.EqualTo(830.0));
        Assert.That(chart.SegmentRuns[0].Points[^1].Value, Is.EqualTo(949.0));

        // Active threshold staleness also works when resumed
        tracker.MarkAcquisitionActive();
        ChannelFreshnessSnapshot thresholdSnap = tracker.GetChannelSnapshot(key, staleAfter: TimeSpan.FromSeconds(2))!;
        Assert.That(thresholdSnap.IsStale, Is.True);
    }

    [Test]
    public async Task BurstyAcquisitionCoalescedWithoutUnboundedPendingGrowthAndPreservesSqliteRecording()
    {
        long nowTicks = 0L;
        var flushedBatches = new List<KeyValuePair<MeasurementChannelKey, ElmAcquisitionObservation>[]>();
        var coalescer = new BoundedUiUpdateCoalescer(
            TimeSpan.FromMilliseconds(50),
            batch => flushedBatches.Add(batch.ToArray()),
            monotonicTickProvider: () => nowTicks,
            monotonicTickFrequencyHz: FakeTickFreq,
            maxPendingKeys: 16);

        MeasurementChannelKey[] keys =
        [
            MeasurementChannelKey.FromOperation(RpmOp, "7E8", "sim-burst"),
            MeasurementChannelKey.FromOperation(CoolantOp, "7E8", "sim-burst"),
            MeasurementChannelKey.FromOperation(SpeedOp, "7E8", "sim-burst"),
            MeasurementChannelKey.FromOperation(RpmOp, "7E9", "sim-burst"),
        ];

        for (int i = 0; i < 5_000; i++)
        {
            nowTicks += 2L; // 2 us apart => entire 5,000-sample burst happens in 10 ms
            MeasurementChannelKey k = keys[i % keys.Length];
            coalescer.Enqueue(k, CreateValidObservation(
                k.ParameterId == 0x05 ? CoolantOp : k.ParameterId == 0x0D ? SpeedOp : RpmOp,
                k.ResponderEcu,
                i,
                0,
                "u",
                i * 10L));
        }

        Assert.That(coalescer.ObservationsIngested, Is.EqualTo(5_000));
        Assert.That(coalescer.PendingKeyCount, Is.EqualTo(4));
        Assert.That(coalescer.MaxPendingKeys, Is.EqualTo(4));
        Assert.That(coalescer.CoalescedCount, Is.EqualTo(4_996));

        Assert.That(coalescer.TryFlushDue(), Is.True);
        Assert.That(flushedBatches, Has.Count.EqualTo(1));
        Assert.That(flushedBatches[0], Has.Length.EqualTo(4));
        Dictionary<MeasurementChannelKey, long> latestMantissas = flushedBatches[0]
            .ToDictionary(static kvp => kvp.Key, static kvp => kvp.Value.Measurement!.Value!.Value.Mantissa);
        Assert.That(latestMantissas[keys[0]], Is.EqualTo(4996));
        Assert.That(latestMantissas[keys[1]], Is.EqualTo(4997));
        Assert.That(latestMantissas[keys[2]], Is.EqualTo(4998));
        Assert.That(latestMantissas[keys[3]], Is.EqualTo(4999));

        // Adversarial distinct-key overflow bound check
        var boundedSmall = new BoundedUiUpdateCoalescer(
            TimeSpan.FromMilliseconds(50),
            _ => { },
            monotonicTickProvider: () => nowTicks,
            monotonicTickFrequencyHz: FakeTickFreq,
            maxPendingKeys: 8);
        for (int i = 0; i < 50; i++)
        {
            var distinctKey = new MeasurementChannelKey("sim-burst", 0x01, (byte)(i & 0xFF), $"op.{i}", $"sig.{i}", "7E8");
            boundedSmall.Enqueue(distinctKey, CreateValidObservation(RpmOp, "7E8", i, 0, "rpm", i));
        }

        Assert.That(boundedSmall.MaxPendingKeys, Is.EqualTo(8));
        Assert.That(boundedSmall.PendingKeyCount, Is.EqualTo(8));
        Assert.That(boundedSmall.OverflowEvictedCount, Is.EqualTo(42));

        // Prove durable SQLite recording captures ALL observations untouched by UI coalescer
        string workspace = Directory.CreateTempSubdirectory("ovl-d2-sqlite-").FullName;
        try
        {
            await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator);
            await session.ConnectAsync(SyntheticElmTranscriptScenario.CreateDefaultTransport(chunkSize: 16));
            var uiCoalescer = new BoundedUiUpdateCoalescer(TimeSpan.FromMilliseconds(500), _ => { });
            int rawCallbackCount = 0;
            using var cts = new CancellationTokenSource();
            await using ElmObservationSource source = session.CreateRecordingSource(
                [RpmOp, CoolantOp],
                TimeSpan.Zero,
                maxCycles: 5,
                obs =>
                {
                    rawCallbackCount++;
                    uiCoalescer.Enqueue(MeasurementChannelKey.FromObservation(obs, "sqlite-test"), obs);
                },
                cts.Token);

            var store = new SqliteSessionStore(workspace);
            RecordingResult result = await RecordingCoordinator.RecordAsync(
                source,
                store,
                RecordingOptions.Default,
                "sim-d2-coalesce",
                cts.Token);

            Assert.That(result.FinalizationConfirmed, Is.True);
            Assert.That(result.CommittedObservationCount, Is.GreaterThanOrEqualTo(10));
            Assert.That(uiCoalescer.ObservationsIngested, Is.EqualTo(rawCallbackCount));
            Assert.That(uiCoalescer.UiFlushesExecuted, Is.EqualTo(0));
            // 2 polled PIDs + 3 initial DTC scans (03, 07, 0A) emitted by ElmObservationSource
            Assert.That(uiCoalescer.MaxPendingKeys, Is.LessThanOrEqualTo(5));
        }
        finally
        {
            if (Directory.Exists(workspace))
            {
                Directory.Delete(workspace, recursive: true);
            }
        }
    }

    [Test]
    public void BoundedDispatcherWorkVerifiedDeterministically()
    {
        long nowTicks = 0L;
        var scheduled = new List<(Action Callback, TimeSpan Delay)>();
        var flushed = new List<IReadOnlyList<KeyValuePair<MeasurementChannelKey, ElmAcquisitionObservation>>>();

        var coalescer = new BoundedUiUpdateCoalescer(
            TimeSpan.FromMilliseconds(50),
            batch => flushed.Add(batch.ToArray()),
            scheduleFlush: (cb, delay) => scheduled.Add((cb, delay)),
            monotonicTickProvider: () => nowTicks,
            monotonicTickFrequencyHz: FakeTickFreq);

        MeasurementChannelKey rpmKey = MeasurementChannelKey.FromOperation(RpmOp, "7E8", "sim-dispatch");
        MeasurementChannelKey coolantKey = MeasurementChannelKey.FromOperation(CoolantOp, "7E8", "sim-dispatch");
        MeasurementChannelKey speedKey = MeasurementChannelKey.FromOperation(SpeedOp, "7E8", "sim-dispatch");

        // 1. First observation schedules immediate flush (delay == Zero)
        coalescer.Enqueue(rpmKey, CreateValidObservation(RpmOp, "7E8", 100, 0, "rpm", 0L));
        Assert.That(scheduled, Has.Count.EqualTo(1));
        Assert.That(scheduled[0].Delay, Is.EqualTo(TimeSpan.Zero));

        scheduled[0].Callback();
        Assert.That(coalescer.UiFlushesExecuted, Is.EqualTo(1));
        Assert.That(flushed, Has.Count.EqualTo(1));

        // 2. Burst of 1,000 observations inside the 50ms window schedules ONLY ONE trailing callback
        nowTicks = 5_000L; // 5 ms
        MeasurementChannelKey[] keys = [rpmKey, coolantKey, speedKey];
        for (int i = 1; i <= 1_000; i++)
        {
            nowTicks += 10L; // ends at 15 ms (< 50 ms)
            MeasurementChannelKey k = keys[i % keys.Length];
            coalescer.Enqueue(k, CreateValidObservation(
                k.ParameterId == 0x05 ? CoolantOp : k.ParameterId == 0x0D ? SpeedOp : RpmOp,
                "7E8",
                i,
                0,
                "u",
                nowTicks));
        }

        Assert.That(coalescer.ScheduledCallbackCount, Is.EqualTo(2));
        Assert.That(scheduled, Has.Count.EqualTo(2));
        Assert.That(scheduled[1].Delay, Is.GreaterThan(TimeSpan.Zero));
        Assert.That(coalescer.TryFlushDue(), Is.False);
        Assert.That(coalescer.UiFlushesExecuted, Is.EqualTo(1));

        // 3. Advance deterministic clock past 50ms and execute the single trailing callback
        nowTicks = 55_000L;
        scheduled[1].Callback();

        Assert.That(coalescer.UiFlushesExecuted, Is.EqualTo(2));
        Assert.That(coalescer.PendingKeyCount, Is.EqualTo(0));
        Assert.That(flushed, Has.Count.EqualTo(2));
        Assert.That(flushed[1], Has.Count.EqualTo(3));

        Dictionary<MeasurementChannelKey, long> latestValues = flushed[1]
            .ToDictionary(static x => x.Key, static x => x.Value.Measurement!.Value!.Value.Mantissa);
        Assert.That(latestValues[rpmKey], Is.EqualTo(999));
        Assert.That(latestValues[coolantKey], Is.EqualTo(1000));
        Assert.That(latestValues[speedKey], Is.EqualTo(998));
    }

    [Test]
    public void ChartIdentityAndD1TruthfulnessCompatibilityIncludingStaWpfRender()
    {
        var d1Tracker = new AcquisitionTruthfulnessTracker(AcquisitionSourceKind.SyntheticSimulator);
        d1Tracker.SetConnectionState(ElmAcquisitionState.Ready, "ELM327 v2.3", "6", discoveredPidCount: 10);
        d1Tracker.BeginRecording("C:\\fake-ws", "sim-d1-d2");

        var d2Tracker = new ChannelFreshnessTracker("sim-d1-d2");
        MeasurementChannelKey key = MeasurementChannelKey.FromOperation(RpmOp, "7E8", "sim-d1-d2");
        d2Tracker.RecordObservation(key, CreateValidObservation(RpmOp, "7E8", 1100, 0, "rpm", 1_000_000L));
        d2Tracker.RecordObservation(key, CreateValidObservation(RpmOp, "7E8", 1300, 0, "rpm", 2_000_000L));
        d2Tracker.RecordObservation(key, CreateValidObservation(RpmOp, "7E8", 1250, 0, "rpm", 500_000L));
        d2Tracker.RecordObservation(key, CreateValidObservation(RpmOp, "7E8", 1450, 0, "rpm", 1_500_000L));
        d2Tracker.SetSelectedChannel(key);

        // Selecting or clearing D2 channels does not alter D1 truthfulness or navigation state
        d1Tracker.RecordLivePreview();
        AcquisitionStatusSnapshot d1Before = d1Tracker.Current;
        d2Tracker.ClearSelection();
        d2Tracker.SetSelectedChannel(key);
        AcquisitionStatusSnapshot d1After = d1Tracker.Current;

        Assert.That(d1After, Is.EqualTo(d1Before));
        Assert.That(d1After.Navigation.CanOpenSession, Is.False);
        Assert.That(d1After.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.PreviewOnlyPending));

        SignalChartProjection projection = LiveChannelChartBuilder.Build(d2Tracker, key);
        Assert.That(projection.SignalId, Is.EqualTo("obd.engine_speed"));
        Assert.That(projection.SourceEcu, Is.EqualTo("7E8"));
        Assert.That(projection.ServiceId, Is.EqualTo(0x01));

        RunOnStaThread(() =>
        {
            var canvas = new Canvas { Width = 640, Height = 240 };
            canvas.Measure(new Size(640, 240));
            canvas.Arrange(new Rect(0, 0, 640, 240));
            var header = new TextBlock();
            var empty = new TextBlock();

            SignalChartRenderer.Render(canvas, header, empty, projection);

            Assert.That(empty.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(header.Text, Does.Contain("Engine Speed RPM"));
            Assert.That(canvas.Children.Count, Is.GreaterThan(0));
        });
    }

    [Test]
    public async Task StaWpfTwoChannelsIsolatePerChannelAgeAndSeparateHeartbeat()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();
            long fakeTicks = 0L;
            var coolantSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var monitor = new AcquisitionMonitor
            {
                MonotonicTickProvider = () => Volatile.Read(ref fakeTicks),
                TransportFactory = () => new ScriptedElmTransport((cmd, _) =>
                {
                    switch (cmd)
                    {
                        case "ATZ":
                            return "ATZ\rELM327 v2.3\r>";
                        case "ATE0" or "ATL0" or "ATS1" or "ATH1" or "ATSP0":
                            return "OK\r>";
                        case "ATDPN":
                            return "A6\r>";
                        case "0100":
                            return "7E8 06 41 00 98 3B A0 11 00\r>";
                        case "0120" or "0140" or "03" or "07" or "0A":
                            return "NO DATA\r>";
                        case "010C":
                            Volatile.Write(ref fakeTicks, 0L);
                            return "7E8 04 41 0C 1F 40\r>"; // 2000 rpm at t = 0s
                        case "0105":
                            Volatile.Write(ref fakeTicks, 4L * Stopwatch.Frequency); // Coolant arrives at t = 4s
                            coolantSent.TrySetResult();
                            return "7E8 03 41 05 7E 00 00 00 00\r>"; // 86 C
                        default:
                            return "NO DATA\r>";
                    }
                }),
            };

            try
            {
                monitor.SetWorkspaceRoot(workspace);
                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);

                // Select only 010C (RPM) and 0105 (Coolant) for polling
                foreach (ElmMonitorChannelItem ch in monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>())
                {
                    ch.IsSelectedForPolling = ch.Operation.WireCommand is "010C" or "0105";
                }

                ElmMonitorChannelItem rpmItem = monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>()
                    .First(static c => c.Operation.WireCommand == "010C");
                ElmMonitorChannelItem coolantItem = monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>()
                    .First(static c => c.Operation.WireCommand == "0105");
                monitor.SimChannelsList.SelectedItem = rpmItem;

                await monitor.StartRecordingAsync(maxCycles: 1, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await coolantSent.Task.ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                // Advance clock to t = 5s (RPM arrived at t=0s, Coolant arrived at t=4s)
                Volatile.Write(ref fakeTicks, 5L * Stopwatch.Frequency);

                monitor.SimChannelsList.SelectedItem = coolantItem;
                await Dispatcher.Yield(DispatcherPriority.Background);
                Assert.That(monitor.AcqAgeText.Text, Is.EqualTo("STALE (1.0 s)"));
                Assert.That(monitor.AcqReading.Text, Does.StartWith("STALE: 86"));
                Assert.That(monitor.AcqHeartbeatText.Text, Is.EqualTo("Stream heartbeat: 1.0 s"));

                monitor.SimChannelsList.SelectedItem = rpmItem;
                await Dispatcher.Yield(DispatcherPriority.Background);
                Assert.That(monitor.AcqAgeText.Text, Is.EqualTo("STALE (5.0 s)"));
                Assert.That(monitor.AcqReading.Text, Is.EqualTo("STALE: 2000 rpm"));
                Assert.That(monitor.AcqHeartbeatText.Text, Is.EqualTo("Stream heartbeat: 1.0 s"));
            }
            finally
            {
                coolantSent.TrySetResult();
                monitor.Dispose();
                CleanupDirectory(workspace);
            }
        }).ConfigureAwait(false);
    }

    [Test]
    public async Task StaWpfEmptySearchFilterClearsStaleReadingAgeQualityAndChart()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();
            var monitor = new AcquisitionMonitor();
            try
            {
                monitor.SetWorkspaceRoot(workspace);
                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);
                await monitor.StartRecordingAsync(maxCycles: 2, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                Assert.That(monitor.AcqReading.Text, Does.StartWith("STALE:"));
                string expectedFinalization = monitor.AcqFinalizationText.Text;
                string expectedPersistence = monitor.AcqPersistenceText.Text;
                bool expectedOpenEnabled = monitor.OpenSessionButton.IsEnabled;

                // Filter to zero matches -> stale sensor details & chart MUST clear, while D1 banners remain intact
                monitor.SimSearch.Text = "nonexistent-sensor-xyz";
                await Dispatcher.Yield(DispatcherPriority.Background);

                Assert.That(monitor.SimChannelsList.Items.Count, Is.EqualTo(0));
                Assert.That(monitor.SimChannelsList.SelectedItem, Is.Null);
                Assert.That(monitor.AcqChannelName.Text, Is.EqualTo("No channel selected"));
                Assert.That(monitor.AcqReading.Text, Is.EqualTo("No matching channel"));
                Assert.That(monitor.AcqAgeText.Text, Is.EqualTo("Age: -"));
                Assert.That(monitor.AcqQualityText.Text, Does.Contain("No channel matches"));
                Assert.That(monitor.AcqChart.SingleProjection, Is.Null);
                Assert.That(monitor.AcqChartEmpty.Visibility, Is.EqualTo(Visibility.Visible));

                Assert.That(monitor.AcqFinalizationText.Text, Is.EqualTo(expectedFinalization));
                Assert.That(monitor.AcqPersistenceText.Text, Is.EqualTo(expectedPersistence));
                Assert.That(monitor.OpenSessionButton.IsEnabled, Is.EqualTo(expectedOpenEnabled));
            }
            finally
            {
                monitor.Dispose();
                CleanupDirectory(workspace);
            }
        }).ConfigureAwait(false);
    }

    [Test]
    public async Task StaWpfMultiEcuRespondersSeparateChannelRowsAndNeverMergeTraces()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();
            int rpmCycle = 0;
            var monitor = new AcquisitionMonitor
            {
                TransportFactory = () => new ScriptedElmTransport((cmd, _) => cmd switch
                {
                    "ATZ" => "ATZ\rELM327 v2.3\r>",
                    "ATE0" or "ATL0" or "ATS1" or "ATH1" or "ATSP0" => "OK\r>",
                    "ATDPN" => "A6\r>",
                    "0100" => "7E8 06 41 00 98 3B A0 11 00\r7E9 06 41 00 10 00 00 00 00\r>",
                    "0120" or "0140" or "03" or "07" or "0A" => "NO DATA\r>",
                    "010C" => (++rpmCycle) switch
                    {
                        1 => "7E8 04 41 0C 0F A0\r7E9 04 41 0C 1F 40\r>", // 7E8=1000 rpm, 7E9=2000 rpm
                        _ => "7E8 04 41 0C 11 94\r7E9 04 41 0C 21 34\r>", // 7E8=1125 rpm, 7E9=2125 rpm
                    },
                    _ => "NO DATA\r>",
                }),
            };

            try
            {
                monitor.SetWorkspaceRoot(workspace);
                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);

                foreach (ElmMonitorChannelItem ch in monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>())
                {
                    ch.IsSelectedForPolling = ch.Operation.WireCommand is "010C" or "010D";
                }

                await monitor.StartRecordingAsync(maxCycles: 2, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                ElmMonitorChannelItem[] rpmRows = monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>()
                    .Where(static c => c.Operation.WireCommand == "010C")
                    .ToArray();
                Assert.That(rpmRows, Has.Length.EqualTo(2));
                Assert.That(rpmRows.Select(static r => r.SourceEcu).ToArray(), Is.EquivalentTo(ExpectedDualEcuIds));

                ElmMonitorChannelItem row7E8 = rpmRows.First(static r => r.SourceEcu == "7E8");
                ElmMonitorChannelItem row7E9 = rpmRows.First(static r => r.SourceEcu == "7E9");

                monitor.SimChannelsList.SelectedItem = row7E8;
                await Dispatcher.Yield(DispatcherPriority.Background);
                Assert.That(monitor.AcqChannelName.Text, Does.Contain("7E8"));
                Assert.That(monitor.AcqReading.Text, Is.EqualTo("STALE: 1125 rpm"));

                monitor.SimChannelsList.SelectedItem = row7E9;
                await Dispatcher.Yield(DispatcherPriority.Background);
                Assert.That(monitor.AcqChannelName.Text, Does.Contain("7E9"));
                Assert.That(monitor.AcqReading.Text, Is.EqualTo("STALE: 2125 rpm"));

                // Anonymous NO DATA on 010D stays labeled (unknown ECU)
                ElmMonitorChannelItem speedRow = monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>()
                    .First(static c => c.Operation.WireCommand == "010D");
                Assert.That(speedRow.SourceEcu, Is.EqualTo(MeasurementChannelKey.UnknownResponder));

                SignalChartProjection chart7E8 = LiveChannelChartBuilder.Build(monitor.FreshnessTracker, row7E8.ChannelKey);
                SignalChartProjection chart7E9 = LiveChannelChartBuilder.Build(monitor.FreshnessTracker, row7E9.ChannelKey);
                Assert.That(chart7E8.SegmentRuns[0].Points.Select(static p => p.Value).ToArray(), Is.EqualTo(ExpectedSta7E8Trace));
                Assert.That(chart7E9.SegmentRuns[0].Points.Select(static p => p.Value).ToArray(), Is.EqualTo(ExpectedSta7E9Trace));
            }
            finally
            {
                monitor.Dispose();
                CleanupDirectory(workspace);
            }
        }).ConfigureAwait(false);
    }

    [Test]
    public async Task StaWpfRestartAcquisitionClearsPriorChannelsAgesAndDynamicEcuRows()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();
            bool secondRun = false;
            var secondRunPollGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondRunReachedPoll = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var monitor = new AcquisitionMonitor
            {
                TransportFactory = () => new ScriptedElmTransport((cmd, _) =>
                {
                    if (!secondRun)
                    {
                        return cmd switch
                        {
                            "ATZ" => "ATZ\rELM327 v2.3\r>",
                            "ATE0" or "ATL0" or "ATS1" or "ATH1" or "ATSP0" => "OK\r>",
                            "ATDPN" => "A6\r>",
                            "0100" => "7E8 06 41 00 98 3B A0 11 00\r>",
                            "010C" => "7E8 04 41 0C 0F A0\r7E9 04 41 0C 1F 40\r>",
                            _ => "NO DATA\r>",
                        };
                    }

                    if (cmd == "010C")
                    {
                        secondRunReachedPoll.TrySetResult();
                        secondRunPollGate.Task.GetAwaiter().GetResult();
                        return "7E8 04 41 0C 0C 80\r>"; // 800 rpm
                    }

                    return cmd switch
                    {
                        "ATZ" => "ATZ\rELM327 v2.3\r>",
                        "ATE0" or "ATL0" or "ATS1" or "ATH1" or "ATSP0" => "OK\r>",
                        "ATDPN" => "A6\r>",
                        "0100" => "7E8 06 41 00 98 3B A0 11 00\r>",
                        _ => "NO DATA\r>",
                    };
                }),
            };

            try
            {
                monitor.SetWorkspaceRoot(workspace);
                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);

                foreach (ElmMonitorChannelItem ch in monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>())
                {
                    ch.IsSelectedForPolling = ch.Operation.WireCommand == "010C";
                }

                await monitor.StartRecordingAsync(maxCycles: 1, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                Assert.That(
                    monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>().Count(static c => c.Operation.WireCommand == "010C"),
                    Is.EqualTo(2));
                string session1Context = monitor.FreshnessTracker.AcquisitionContext;

                // Start second acquisition and verify prior channels/ages/dynamic ECU rows are wiped immediately
                secondRun = true;
                Task start2 = monitor.StartRecordingAsync(maxCycles: 1, pollInterval: TimeSpan.Zero);
                await secondRunReachedPoll.Task.ConfigureAwait(true);
                await Dispatcher.Yield(DispatcherPriority.Background);

                Assert.That(monitor.FreshnessTracker.AcquisitionContext, Is.Not.EqualTo(session1Context));
                Assert.That(monitor.FreshnessTracker.TrackedChannelCount, Is.EqualTo(0));
                Assert.That(
                    monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>().Count(static c => c.Operation.WireCommand == "010C"),
                    Is.EqualTo(1));
                Assert.That(monitor.AcqReading.Text, Is.EqualTo("Waiting for reply..."));
                Assert.That(monitor.AcqAgeText.Text, Is.EqualTo("Age: -"));
                Assert.That(monitor.AcqHeartbeatText.Text, Is.EqualTo("Stream heartbeat: -"));

                secondRunPollGate.TrySetResult();
                await start2.ConfigureAwait(true);
                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                Assert.That(monitor.AcqReading.Text, Is.EqualTo("STALE: 800 rpm"));
                Assert.That(monitor.OpenSessionButton.IsEnabled, Is.True);
            }
            finally
            {
                secondRunPollGate.TrySetResult();
                monitor.Dispose();
                CleanupDirectory(workspace);
            }
        }).ConfigureAwait(false);
    }

    [Test]
    public async Task StaWpfCoexistenceWithD1TruthfulnessAndD3TabUnloadReloadResync()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();
            var cycle1Done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowCycle2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int rpmCount = 0;

            var monitor = new AcquisitionMonitor
            {
                TransportFactory = () => new ScriptedElmTransport((cmd, _) =>
                {
                    if (cmd == "010C")
                    {
                        rpmCount++;
                        if (rpmCount == 1)
                        {
                            return "7E8 04 41 0C 0C 80\r>"; // 800 rpm
                        }

                        cycle1Done.TrySetResult();
                        allowCycle2.Task.GetAwaiter().GetResult();
                        return "7E8 04 41 0C 0F A0\r>"; // 1000 rpm
                    }

                    return cmd switch
                    {
                        "ATZ" => "ATZ\rELM327 v2.3\r>",
                        "ATE0" or "ATL0" or "ATS1" or "ATH1" or "ATSP0" => "OK\r>",
                        "ATDPN" => "A6\r>",
                        "0100" => "7E8 06 41 00 98 3B A0 11 00\r>",
                        _ => "NO DATA\r>",
                    };
                }),
            };

            try
            {
                monitor.SetWorkspaceRoot(workspace);
                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);

                foreach (ElmMonitorChannelItem ch in monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>())
                {
                    ch.IsSelectedForPolling = ch.Operation.WireCommand == "010C";
                }

                await monitor.StartRecordingAsync(maxCycles: 2, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await cycle1Done.Task.ConfigureAwait(true);
                await Dispatcher.Yield(DispatcherPriority.Background);

                // D1 state while recording
                Assert.That(monitor.CurrentStatus.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.PreviewOnlyPending));
                Assert.That(monitor.OpenSessionButton.IsEnabled, Is.False);

                // Simulate D3 tab switch unload during active recording -> must NOT stop recording
                monitor.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                Assert.That(monitor.LifecycleController.IsUiAttached, Is.False);
                Assert.That(monitor.IsRecording, Is.True);

                // Allow cycle 2 to complete while UI is unloaded
                allowCycle2.TrySetResult();
                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                // Simulate D3 tab return reload -> resyncs D1, D2, and D3 state cleanly
                monitor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                await Dispatcher.Yield(DispatcherPriority.Background);

                Assert.That(monitor.LifecycleController.IsUiAttached, Is.True);
                Assert.That(monitor.CurrentStatus.PersistenceState, Is.EqualTo(AcquisitionPersistenceState.SessionConfirmedComplete));
                Assert.That(monitor.OpenSessionButton.IsEnabled, Is.True);
                Assert.That(monitor.AcqFinalizationText.Text, Does.Contain("Confirmed Complete"));
                Assert.That(monitor.AcqReading.Text, Is.EqualTo("STALE: 1000 rpm"));
                Assert.That(monitor.AcqAgeText.Text, Does.StartWith("STALE ("));

                ElmMonitorChannelItem rpmItem = monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>()
                    .First(static c => c.Operation.WireCommand == "010C");
                ChannelFreshnessSnapshot? snap = monitor.FreshnessTracker.GetChannelSnapshot(rpmItem.ChannelKey);
                Assert.That(snap, Is.Not.Null);
                Assert.That(snap!.RetainedSampleCount, Is.EqualTo(2));
                Assert.That(snap.IsStale, Is.True);
            }
            finally
            {
                allowCycle2.TrySetResult();
                monitor.Dispose();
                CleanupDirectory(workspace);
            }
        }).ConfigureAwait(false);
    }

    [Test]
    public async Task TabUnloadAndReloadDoesNotWedgeCoalescerOrReplaySameUtcSamplesOutOfOrder()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            string workspace = CreateTempWorkspace();
            var cycle2Done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowCycle3 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int rpmPollCount = 0;

            var monitor = new AcquisitionMonitor
            {
                TransportFactory = () => new ScriptedElmTransport((cmd, _) =>
                {
                    if (cmd == "010C")
                    {
                        int n = Interlocked.Increment(ref rpmPollCount);
                        if (n == 1)
                        {
                            return "7E8 04 41 0C 0F A0\r>"; // 1000 rpm
                        }

                        if (n == 2)
                        {
                            cycle2Done.TrySetResult();
                            return "7E8 04 41 0C 13 88\r>"; // 1250 rpm (close in UTC to cycle 1!)
                        }

                        allowCycle3.Task.GetAwaiter().GetResult();
                        return "7E8 04 41 0C 17 70\r>"; // 1500 rpm
                    }

                    return cmd switch
                    {
                        "ATZ" => "ATZ\rELM327 v2.3\r>",
                        "ATE0" or "ATL0" or "ATS1" or "ATH1" or "ATSP0" => "OK\r>",
                        "ATDPN" => "A6\r>",
                        "0100" => "7E8 06 41 00 98 3B A0 11 00\r>",
                        _ => "NO DATA\r>",
                    };
                }),
            };

            try
            {
                monitor.SetWorkspaceRoot(workspace);
                monitor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                await monitor.ConnectSimulatorAsync().ConfigureAwait(true);

                ElmMonitorChannelItem[] allItems = monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>().ToArray();
                foreach (ElmMonitorChannelItem item in allItems)
                {
                    item.IsSelectedForPolling = item.Operation.WireCommand == "010C";
                }

                await monitor.StartRecordingAsync(maxCycles: 3, pollInterval: TimeSpan.Zero).ConfigureAwait(true);
                await cycle2Done.Task.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(true);
                await Dispatcher.Yield(DispatcherPriority.Background);

                // Simulate multiple rapid Unloaded/Loaded cycles while recording (F-W4-1 & F-W4-2).
                monitor.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                monitor.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                await Dispatcher.Yield(DispatcherPriority.Background);

                allowCycle3.TrySetResult();
                await WaitForRecordingTaskAndDispatcherAsync(monitor).ConfigureAwait(true);

                ElmMonitorChannelItem rpmItem = monitor.SimChannelsList.Items.Cast<ElmMonitorChannelItem>()
                    .First(static c => c.Operation.WireCommand == "010C");
                ChannelFreshnessSnapshot? snap = monitor.FreshnessTracker.GetChannelSnapshot(rpmItem.ChannelKey);
                Assert.That(snap, Is.Not.Null);
                Assert.That(snap!.HasClockDiscontinuity, Is.False, "Resync after Loaded must not replay older samples and fabricate clock discontinuities.");
                Assert.That(snap.RetainedSampleCount, Is.EqualTo(3));
                Assert.That(monitor.AcqReading.Text, Is.EqualTo("STALE: 1500 rpm"));
            }
            finally
            {
                allowCycle3.TrySetResult();
                monitor.Dispose();
                CleanupDirectory(workspace);
            }
        }).ConfigureAwait(false);
    }

    private static ElmAcquisitionObservation CreateValidObservation(
        ElmApprovedOperation op,
        string? sourceEcu,
        long mantissa,
        sbyte scaleExponent,
        string unit,
        long sourceTicks,
        DateTimeOffset? observedUtc = null)
    {
        byte service = op.ExpectedService ?? 0x01;
        byte pid = op.ExpectedParameterId ?? 0x00;
        string signalId = MeasurementChannelKey.ResolveSignalId(op);
        var fp = new FixedPointValue(mantissa, scaleExponent);
        var measurement = new DecodedDiagnosticMeasurement(
            signalId,
            DiagnosticEntityKind.EcuCalculatedMeasurement,
            string.IsNullOrWhiteSpace(sourceEcu) ? null : sourceEcu.Trim(),
            service,
            pid,
            FrameNumber: null,
            CapabilityAvailability.Supported,
            SampleValidity.Valid,
            unit,
            fp,
            "410C0000",
            "OVL-Test",
            "1.0",
            "1.0",
            FailureReason: null,
            DiagnosticQueryOutcome.PositiveResponse);

        return new ElmAcquisitionObservation(
            op,
            observedUtc ?? DateTimeOffset.UtcNow,
            sourceTicks,
            sourceEcu,
            measurement,
            [],
            ElmResponseStatus.Ok,
            DiagnosticQueryOutcome.PositiveResponse,
            "7E8 04 41 0C 00 00",
            IsDurablyConfirmed: false);
    }

    private static async Task WaitForRecordingTaskAndDispatcherAsync(AcquisitionMonitor monitor)
    {
        if (monitor.ActiveRecordingTask is not null)
        {
            await monitor.ActiveRecordingTask.ConfigureAwait(true);
        }

        await Dispatcher.Yield(DispatcherPriority.Background);
    }

    private static Task RunOnWpfDispatcherAsync(Func<Task> action)
    {
        Dispatcher dispatcher = EnsureWpfDispatcher();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.BeginInvoke(async () =>
        {
            try
            {
                await action().ConfigureAwait(true);
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    private static Dispatcher EnsureWpfDispatcher()
    {
        lock (WpfHostLock)
        {
            if (Application.Current?.Dispatcher is Dispatcher existingAppDispatcher)
            {
                s_wpfDispatcher = existingAppDispatcher;
                return existingAppDispatcher;
            }

            if (s_wpfDispatcher is not null)
            {
                return s_wpfDispatcher;
            }

            using var ready = new ManualResetEventSlim(false);
            Dispatcher? created = null;
            Exception? startupError = null;
            var uiThread = new Thread(() =>
            {
                try
                {
                    var dispatcher = Dispatcher.CurrentDispatcher;
                    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                    if (Application.Current is null)
                    {
                        var app = new Application
                        {
                            ShutdownMode = ShutdownMode.OnExplicitShutdown,
                        };
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary
                        {
                            Source = new Uri("/OpenVehicleLab.Desktop;component/Workbench.xaml", UriKind.Relative),
                        });
                    }

                    created = dispatcher;
                    ready.Set();
                    Dispatcher.Run();
                }
                catch (Exception ex)
                {
                    startupError = ex;
                    ready.Set();
                }
            });
            uiThread.SetApartmentState(ApartmentState.STA);
            uiThread.IsBackground = true;
            uiThread.Start();
            ready.Wait();

            if (startupError is not null)
            {
                ExceptionDispatchInfo.Capture(startupError).Throw();
            }

            s_wpfDispatcher = created!;
            return s_wpfDispatcher;
        }
    }

    private static string CreateTempWorkspace() =>
        Directory.CreateTempSubdirectory("ovl-d2-test-").FullName;

    private static void CleanupDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static void RunOnStaThread(Action action)
    {
        ExceptionDispatchInfo? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                captured = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        captured?.Throw();
    }
}
