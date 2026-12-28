using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class DesktopAndCorrelationRegressionTests
{
    private static readonly int[] ExpectedClockSegments12 = [1, 2];
    [Test]
    public void SpecializedHandlersRejectUnrelatedExpectedParametersAndFrames()
    {
        var responses = new[]
        {
            // Expected PID 0x20, received bitmap PID 0x00 -> must NOT be recorded into capabilities.
            new DiagnosticResponseEnvelope("7E8", 0x01, "4100BE3EA813", ExpectedParameterId: 0x20),
            // Expected PID 0x05, received PID 0x01 monitor status -> must NOT be added to MonitorStatuses.
            new DiagnosticResponseEnvelope("7E8", 0x01, "410100076500", ExpectedParameterId: 0x05),
            // Expected Frame 1, received Service 02 PID 0x02 Frame 0 -> must NOT associate FreezeFrameDTC.
            new DiagnosticResponseEnvelope("7E8", 0x02, "4202000118", ExpectedParameterId: 0x02, ExpectedFrame: 1),
            // Expected MID 0x02, received Service 06 MID 0x01 -> must NOT be added to MonitorTestResults.
            new DiagnosticResponseEnvelope("7E8", 0x06, "46010B0A001000050050", ExpectedParameterId: 0x02),
            // Expected Service 06, received positive Service 01 response -> UnrelatedResponse.
            new DiagnosticResponseEnvelope("7E8", 0x06, "410564"),
        };

        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            manualDtcs: null,
            responses);

        Assert.That(report.CapabilitySummaries, Is.Empty);
        Assert.That(report.MonitorStatuses, Is.Empty);
        Assert.That(report.MonitorTestResults, Is.Empty);
        Assert.That(report.FreezeFrameAssociations, Is.Empty);
        Assert.That(report.QueryOutcomes, Has.Length.EqualTo(5));
        Assert.That(report.QueryOutcomes, Is.All.EqualTo(DiagnosticQueryOutcome.UnrelatedResponse));
        Assert.That(report.MalformedResponses, Has.Length.EqualTo(5));
    }

    [Test]
    public void UnknownEcuFreezeFrameMeasurementsAreNeverMergedIntoSingleEcuGroup()
    {
        var responses = new[]
        {
            new DiagnosticResponseEnvelope(null, 0x02, "4202000118", ExpectedParameterId: 0x02, ExpectedFrame: 0),
            new DiagnosticResponseEnvelope(null, 0x02, "42050000", ExpectedParameterId: 0x05, ExpectedFrame: 0),
            new DiagnosticResponseEnvelope("   ", 0x02, "420C001F40", ExpectedParameterId: 0x0C, ExpectedFrame: 0),
        };

        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            manualDtcs: null,
            responses);

        Assert.That(report.FreezeFrameAssociations, Has.Length.EqualTo(2));
        Assert.That(report.FreezeFrameAssociations.All(a => a.SourceEcu is null && a.TriggeringDtc is null), Is.True);
        Assert.That(report.FreezeFrameAssociations.All(a => a.Measurements.Length == 1), Is.True);
        Assert.That(report.MissingInformation, Has.Some.Contains("unknown ECU identity"));
    }

    [Test]
    public void SensorCatalogSeparatesAvailabilityStatesAndNeverDisplaysUnsupportedAsZero()
    {
        var responses = new[]
        {
            // ECU 7E8 supports PID 05 (coolant) and PID 0B (undecoded test bit? PID 0B is cataloged, pick undecoded PID 15 = bit 21 -> byte 2 bit 3)
            // PID 05 supported (bit 5 -> 0x08000000), PID 0A unsupported (0), PID 15 supported undecoded (bit 21 -> 0x00000800)
            new DiagnosticResponseEnvelope("7E8", 0x01, "410008000800", ExpectedParameterId: 0x00),
            // Coolant = -40 degC (0x00 -> valid extreme low triggers demo anomaly)
            new DiagnosticResponseEnvelope("7E8", 0x01, "410500", ExpectedParameterId: 0x05),
            // Unsupported Fuel Pressure (PID 0A) negative response 7F 01 12
            new DiagnosticResponseEnvelope("7E8", 0x01, "7F0112", ExpectedParameterId: 0x0A),
            // Stored DTC P0118 from 7E8
            new DiagnosticResponseEnvelope("7E8", 0x03, "43010118"),
        };

        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            manualDtcs: null,
            responses, sessionOrigin: EvidenceOrigin.Synthetic);

        var rows = DiagnosticSensorCatalogBuilder.Build(report);

        DiagnosticSensorCatalogRow coolant = rows.Single(r => r.SignalId == "obd.coolant_temp" && r.SourceEcu == "7E8");
        Assert.That(coolant.AvailabilityState, Is.EqualTo(DiagnosticSensorAvailabilityState.SupportedDecoded));
        Assert.That(coolant.ValueDisplay, Is.EqualTo("-40"));
        Assert.That(coolant.RelatedDtcs, Does.Contain("P0118"));
        Assert.That(coolant.RelatedFindings, Does.Contain("ovl.rule.demo.ect_out_of_range"));

        DiagnosticSensorCatalogRow fuelPressure = rows.First(r => r.SignalId == "obd.fuel_pressure" && r.SourceEcu == "7E8");
        Assert.That(fuelPressure.AvailabilityState, Is.EqualTo(DiagnosticSensorAvailabilityState.Unsupported));
        Assert.That(fuelPressure.ValueDisplay, Is.Not.EqualTo("0"));

        Assert.That(rows, Has.Some.Matches<DiagnosticSensorCatalogRow>(r => r.AvailabilityState == DiagnosticSensorAvailabilityState.SupportedUndecoded));
        Assert.That(rows, Has.Some.Matches<DiagnosticSensorCatalogRow>(r => r.AvailabilityState == DiagnosticSensorAvailabilityState.EnhancedRequired));
        Assert.That(rows, Has.Some.Matches<DiagnosticSensorCatalogRow>(r => r.AvailabilityState == DiagnosticSensorAvailabilityState.ExternalMeasurementRequired));
    }

    [Test]
    public void ResearchLinkBuilderRedactsVinsAndLocalPathsAndAllowsOnlyHttps()
    {
        string raw = @"Check C:\Users\private\capture.sqlite and \\fileserver\share\notes.txt for 1HGCM82633A004352 /home/dev/test.db P0171";
        string sanitized = DiagnosticResearchLinkBuilder.SanitizeText(raw);

        Assert.That(sanitized, Does.Not.Contain("1HGCM82633A004352"));
        Assert.That(sanitized, Does.Not.Contain(@"C:\Users\private"));
        Assert.That(sanitized, Does.Not.Contain(@"\\fileserver\share"));
        Assert.That(sanitized, Does.Not.Contain("/home/dev"));
        Assert.That(sanitized, Does.Contain("P0171"));

        var links = DiagnosticResearchLinkBuilder.BuildLinks(sanitized);
        Assert.That(links.Length, Is.GreaterThanOrEqualTo(4));
        Assert.That(links.All(l => DiagnosticResearchLinkBuilder.TryValidateLaunchUrl(l.Url, out _)), Is.True);
        Assert.That(links.Single(l => l.SourceName.Contains("NHTSA", StringComparison.Ordinal)).Caveat, Does.Contain("UK/EU"));

        Assert.That(DiagnosticResearchLinkBuilder.TryValidateLaunchUrl("http://example.com", out _), Is.False);
        Assert.That(DiagnosticResearchLinkBuilder.TryValidateLaunchUrl("file:///C:/temp/x.html", out _), Is.False);
        Assert.That(DiagnosticResearchLinkBuilder.TryValidateLaunchUrl("javascript:alert(1)", out _), Is.False);
    }

    [Test]
    public void ExceedingResponseBoundMarksPartialAnalysis()
    {
        DiagnosticResponseEnvelope[] many = Enumerable.Range(0, OfflineDiagnosticInvestigator.MaxResponseEnvelopes + 4)
            .Select(_ => new DiagnosticResponseEnvelope("7E8", 0x01, "41055A", ExpectedParameterId: 0x05))
            .ToArray();

        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            manualDtcs: null,
            many);

        Assert.That(report.IsPartialAnalysis, Is.True);
        Assert.That(report.PartialAnalysisReason, Does.Contain(OfflineDiagnosticInvestigator.MaxResponseEnvelopes.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(report.ObservedRawResponses, Has.Length.EqualTo(OfflineDiagnosticInvestigator.MaxResponseEnvelopes));
    }

    [Test]
    public void ExpandedSaeJ1979SingleValueAndMultiFieldPidsDecodeAccurately()
    {
        // Newly added single-value catalog PIDs (2.1)
        Assert.That(ObdPidDecoder.DecodeResponse([0x41, 0x21, 0x01, 0x00], "7E8").Value, Is.EqualTo(new FixedPointValue(256, 0)));
        Assert.That(ObdPidDecoder.DecodeResponse([0x41, 0x22, 0x00, 0x64], "7E8").Value, Is.EqualTo(new FixedPointValue(7900, -3)));
        Assert.That(ObdPidDecoder.DecodeResponse([0x41, 0x23, 0x01, 0x90], "7E8").Value, Is.EqualTo(new FixedPointValue(4000, 0)));
        Assert.That(ObdPidDecoder.DecodeResponse([0x41, 0x2E, 0xFF], "7E8").Value, Is.EqualTo(new FixedPointValue(10000, -2)));
        Assert.That(ObdPidDecoder.DecodeResponse([0x41, 0x30, 0x0A], "7E8").Value, Is.EqualTo(new FixedPointValue(10, 0)));
        Assert.That(ObdPidDecoder.DecodeResponse([0x41, 0x31, 0x02, 0x00], "7E8").Value, Is.EqualTo(new FixedPointValue(512, 0)));
        Assert.That(ObdPidDecoder.DecodeResponse([0x41, 0x3C, 0x17, 0x70], "7E8").Value, Is.EqualTo(new FixedPointValue(5600, -1)));
        Assert.That(ObdPidDecoder.DecodeResponse([0x41, 0x3D, 0x17, 0x70], "7E8").Value, Is.EqualTo(new FixedPointValue(5600, -1)));
        Assert.That(ObdPidDecoder.DecodeResponse([0x41, 0x44, 0x80, 0x00], "7E8").Value, Is.EqualTo(new FixedPointValue(10000, -4)));
        Assert.That(ObdPidDecoder.DecodeResponse([0x41, 0x45, 0x80], "7E8").Value, Is.EqualTo(new FixedPointValue(5020, -2)));
        Assert.That(ObdPidDecoder.DecodeResponse([0x41, 0x47, 0x80], "7E8").Value, Is.EqualTo(new FixedPointValue(5020, -2)));
        Assert.That(ObdPidDecoder.DecodeResponse([0x41, 0x49, 0xFF], "7E8").Value, Is.EqualTo(new FixedPointValue(10000, -2)));
        Assert.That(ObdPidDecoder.DecodeResponse([0x41, 0x4A, 0x00], "7E8").Value, Is.EqualTo(new FixedPointValue(0, -2)));
        Assert.That(ObdPidDecoder.DecodeResponse([0x41, 0x4C, 0x80], "7E8").Value, Is.EqualTo(new FixedPointValue(5020, -2)));
        Assert.That(ObdPidDecoder.DecodeResponse([0x41, 0x4D, 0x00, 0x3C], "7E8").Value, Is.EqualTo(new FixedPointValue(60, 0)));
        Assert.That(ObdPidDecoder.DecodeResponse([0x41, 0x4E, 0x00, 0x78], "7E8").Value, Is.EqualTo(new FixedPointValue(120, 0)));

        // Multi-field Fuel-System Status PID 0x03 (valid + invalid multi-bit)
        Assert.That(ObdFuelSystemStatus.TryParse([0x41, 0x03, 0x02, 0x00], "7E8", out ObdFuelSystemStatus? fs, out _, out DiagnosticQueryOutcome fsOutcome), Is.True);
        Assert.That(fsOutcome, Is.EqualTo(DiagnosticQueryOutcome.PositiveResponse));
        Assert.That(fs!.System1State, Is.EqualTo(ObdFuelSystemState.ClosedLoopUsingO2Feedback));
        Assert.That(fs.System2State, Is.EqualTo(ObdFuelSystemState.NotReported));

        Assert.That(ObdFuelSystemStatus.TryParse([0x41, 0x03, 0x03, 0x00], "7E8", out _, out _, out DiagnosticQueryOutcome fsBadOutcome), Is.False);
        Assert.That(fsBadOutcome, Is.EqualTo(DiagnosticQueryOutcome.MalformedResponse));

        // Multi-field Narrowband O2 (0xFF = STFT not used) + Wideband Voltage (0x24) + Wideband Current (0x34)
        Assert.That(ObdOxygenSensorReading.TryParse([0x41, 0x14, 0x64, 0xFF], "7E8", out ObdOxygenSensorReading? nb, out _, out _), Is.True);
        Assert.That(nb!.VoltageVolts, Is.EqualTo(new FixedPointValue(500, -3)));
        Assert.That(nb.TrimUsedInCalculation, Is.False);
        Assert.That(nb.ShortTermFuelTrimPercent, Is.Null);

        Assert.That(ObdOxygenSensorReading.TryParse([0x41, 0x24, 0x80, 0x00, 0x40, 0x00], "7E8", out ObdOxygenSensorReading? wbv, out _, out _), Is.True);
        Assert.That(wbv!.EquivalenceRatioLambda, Is.EqualTo(new FixedPointValue(10000, -4)));
        Assert.That(wbv.VoltageVolts, Is.EqualTo(new FixedPointValue(20000, -4)));

        Assert.That(ObdOxygenSensorReading.TryParse([0x41, 0x34, 0x80, 0x00, 0x81, 0x00], "7E8", out ObdOxygenSensorReading? wbi, out _, out _), Is.True);
        Assert.That(wbi!.CurrentMilliAmps, Is.EqualTo(new FixedPointValue(1000, -3)));
    }

    [Test]
    public void SensorOverviewHistoryAndChartSeparateClockDomainsAndBreakAcrossGapsAndInvalids()
    {
        var clockSegments = new[]
        {
            new OpenVehicleLab.Core.Time.ClockSegment(1, "sim", "device-monotonic", 1_000_000),
            new OpenVehicleLab.Core.Time.ClockSegment(2, "sim", "device-monotonic", 1_000_000),
        };
        var responses = new DiagnosticResponseEnvelope[]
        {
            new("7E8", 0x01, "41 0C 0C 80", 0x0C, EvidenceReference: new("s", 1, 1, 1_000_000, 1, "7E8", "410C0C80", false)),
            new("7E8", 0x01, "41 0C 11 94", 0x0C, EvidenceReference: new("s", 2, 1, 2_000_000, 2, "7E8", "410C1194", false)),
            // Invalid sample breaks run 1
            new("7E8", 0x01, "41 0C 1A", 0x0C, EvidenceReference: new("s", 3, 1, 3_000_000, 3, "7E8", "410C1A", false)),
            new("7E8", 0x01, "41 0C 17 70", 0x0C, EvidenceReference: new("s", 4, 1, 4_000_000, 4, "7E8", "410C1770", false)),
            // Loss gap at appendIndex 5 separates append 4 and append 6
            new("7E8", 0x01, "41 0C 1B 58", 0x0C, EvidenceReference: new("s", 6, 1, 6_000_000, 6, "7E8", "410C1B58", false)),
            // Segment 2 kept completely separate
            new("7E8", 0x01, "41 0C 0B B8", 0x0C, EvidenceReference: new("s", 7, 2, 500_000, 7, "7E8", "410C0BB8", false)),
        };

        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            manualDtcs: null,
            responses,
            sessionId: "s",
            evidenceDigest: null,
            clockSegments: [.. clockSegments],
            lossGapAppendIndices: [5L]);

        var rows = DiagnosticSensorCatalogBuilder.Build(report);
        DiagnosticSensorCatalogRow rpmRow = rows.Single(r => r.SignalId == "obd.engine_speed" && r.SourceEcu == "7E8" && r.ServiceId == 0x01);
        Assert.That(rpmRow.ObservationCount, Is.EqualTo(6));
        Assert.That(rpmRow.MinValueDisplay, Is.EqualTo("750"));
        Assert.That(rpmRow.MaxValueDisplay, Is.EqualTo("1750"));
        Assert.That(rpmRow.LatestTimestampDisplay, Does.Contain("recorded"));

        var history = DiagnosticSensorCatalogBuilder.BuildHistory(report, rpmRow);
        Assert.That(history, Has.Length.EqualTo(6));

        SignalChartProjection chartSeg1 = SignalChartProjection.Build(report, rpmRow, requestedClockSegmentId: 1);
        Assert.That(chartSeg1.AvailableClockSegments.ToArray(), Is.EqualTo(ExpectedClockSegments12));
        Assert.That(chartSeg1.TimeAxisUnit, Does.StartWith("s"));
        Assert.That(chartSeg1.SegmentRuns, Has.Length.EqualTo(3)); // [800,1125], [1500], [1750]
        Assert.That(chartSeg1.InvalidMarkers, Has.Length.EqualTo(1));
        Assert.That(chartSeg1.GapMarkers, Has.Length.EqualTo(1));

        SignalChartProjection chartSeg2 = SignalChartProjection.Build(report, rpmRow, requestedClockSegmentId: 2);
        Assert.That(chartSeg2.SelectedClockSegmentId, Is.EqualTo(2));
        Assert.That(chartSeg2.EmptyReason, Does.Contain("Only 1 valid"));
    }

    [Test]
    public void FuelTrimBankImbalanceAndVoltageRulesRequireMatchingContext()
    {
        var insufficientResponses = new DiagnosticResponseEnvelope[]
        {
            new("7E8", 0x01, "41 07 99", 0x07), // LTFT B1 only -> cannot compare banks
            new("7E8", 0x01, "41 42 27 10", 0x42), // 10.000V without RPM -> cannot judge charging band
        };
        DiagnosticInvestigationReport insufficient = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown, null, insufficientResponses, sessionOrigin: EvidenceOrigin.Synthetic);
        Assert.That(insufficient.CalculatedFindings, Is.Empty);
        Assert.That(insufficient.RuleAssessmentNotes, Has.Some.Contains("fuel_trim_bank_imbalance"));
        Assert.That(insufficient.RuleAssessmentNotes, Has.Some.Contains("voltage_out_of_demo_band"));

        var anomalousResponses = new DiagnosticResponseEnvelope[]
        {
            new("7E8", 0x01, "41 0C 0D 48", 0x0C), // 850 rpm
            new("7E8", 0x01, "41 07 9A", 0x07),    // LTFT B1 ~ +20.31%
            new("7E8", 0x01, "41 09 80", 0x09),    // LTFT B2 = 0.00%
            new("7E8", 0x01, "41 42 2A F8", 0x42), // 11.000 V while running
        };
        DiagnosticInvestigationReport anomalous = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown, null, anomalousResponses, sessionOrigin: EvidenceOrigin.Synthetic);
        Assert.That(anomalous.CalculatedFindings.Select(f => f.RuleId), Does.Contain("ovl.rule.demo.fuel_trim_bank_imbalance"));
        Assert.That(anomalous.CalculatedFindings.Select(f => f.RuleId), Does.Contain("ovl.rule.demo.voltage_out_of_demo_band"));
    }
}
