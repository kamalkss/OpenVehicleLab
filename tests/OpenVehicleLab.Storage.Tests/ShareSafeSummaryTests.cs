using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Cli;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>CAR-47: a summary of one recording that is safe to send to someone else.</summary>
[TestFixture]
public sealed class ShareSafeSummaryTests
{
    private const string Vin = "PLANTEDVIN1234567";
    private const string PrivatePath = @"C:\Users\planted-person\secret";
    private const string Address = "0A1B2C3D4E5F";

    [Test]
    public void PlantedPrivateTextNeverAppears()
    {
        var report = new DiagnosticInvestigationReport(
            VehicleApplicabilityProfile.Unknown,
            ObservedRawResponses: [],
            ReportedDtcs:
            [
                new ParsedDiagnosticTroubleCode([], "SAE", DtcNamespace.SaeJ2012Standard, "P0171", PrivatePath,
                    DtcStatusCategory.Stored, null, null, false, Vin, "test", "1.0"),
            ],
            DtcKnowledgeMatches: [],
            DecodedMeasurements: [],
            MalformedResponses: [Address],
            CalculatedFindings: [],
            MissingInformation: [PrivatePath],
            FurtherInvestigation: [Address],
            ExplicitLimitations: [Vin],
            SessionId: Address,
            MonitorStatuses: [],
            MonitorTestResults: [],
            FreezeFrameAssociations: [],
            FuelSystemStatuses: [],
            OxygenSensorReadings: [],
            ClockSegments: [],
            ImportedMeasurements: [],
            CapabilitySummaries: [],
            CalibrationIds: [new ObdCalibrationId("7E8", Vin)]);

        string text = ShareSafeSummary.Write(report, new Dictionary<byte, bool> { [0x03] = true }, "real car (unverified)", "Complete");

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("P0171").And.Contain("module unlabelled"));
            Assert.That(text, Does.Not.Contain(Vin).And.Not.Contain("planted-person").And.Not.Contain(Address));
        });
    }

    [Test]
    public void WhatWasNotReadComesFirstAndAnEmptyListIsNeverHealthy()
    {
        var report = new DiagnosticInvestigationReport(
            VehicleApplicabilityProfile.Unknown, [], [], [], [], [], [], [], [], [],
            MonitorStatuses: [], MonitorTestResults: [], FreezeFrameAssociations: [], FuelSystemStatuses: [],
            OxygenSensorReadings: [], ClockSegments: [], ImportedMeasurements: [], CalibrationIds: [], CapabilitySummaries: []);

        string text = ShareSafeSummary.Write(
            report, new Dictionary<byte, bool> { [0x03] = true, [0x07] = false }, "real car (unverified)", "Partial");

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("Stored codes: read"));
            Assert.That(text, Does.Contain("Pending codes: NOT fully read"));
            Assert.That(text, Does.Contain("Permanent codes: NOT asked"));
            Assert.That(text.IndexOf("NOT asked", StringComparison.Ordinal), Is.LessThan(text.IndexOf("Fault codes returned", StringComparison.Ordinal)));
            Assert.That(text, Does.Contain("does not mean the car is healthy"));
            Assert.That(text, Does.Not.Contain("No faults"));
        });
    }

    [TestCase("car-renamed-simulation", false, null, "simulator (invented values, not a vehicle)")]
    [TestCase("car-renamed-bench", true, "bench-pretend-lexus-is250", "desk bench (invented values, not a vehicle)")]
    [TestCase("sim-renamed-car", true, "car-lexus-is250", "real car (unverified)")]
    public async Task TheSourceComesFromTheSavedRecordingNotItsFolderName(
        string sessionId, bool liveAdapter, string? scenarioId, string expected)
    {
        string workspace = Path.Combine(Path.GetTempPath(), "ovl-summary-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            var store = new SqliteSessionStore(workspace);
            ElmSourceProvenance provenance = liveAdapter ? ElmSourceProvenance.LiveAdapter : ElmSourceProvenance.Simulator;
            await using (var session = scenarioId is null ? new ElmAcquisitionSession(provenance) : new ElmAcquisitionSession(provenance, scenarioId: scenarioId))
            {
                await using IElmTextTransport transport = SyntheticElmTranscriptScenario.CreateDefaultTransport(chunkSize: 9);
                await session.ConnectAsync(transport);
                var source = session.CreateRecordingSource(ElmOperationPolicy.PolledMeasurementOperations, TimeSpan.Zero, maxCycles: 1, onObservation: null);
                await RecordingCoordinator.RecordAsync(source, store, sessionId: sessionId);
            }

            using var output = new StringWriter();
            using var error = new StringWriter();
            int code = CommandDispatcher.Run(["summary", "--workspace", workspace, "--session", sessionId], output, error);

            Assert.That(code, Is.EqualTo(ExitCodes.Success), error.ToString());
            Assert.That(output.ToString(), Does.Contain("Source: " + expected));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(workspace, recursive: true);
        }
    }

    [Test]
    public async Task TheCommandWritesTheSummaryForASavedRecording()
    {
        string workspace = Path.Combine(Path.GetTempPath(), "ovl-summary-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        try
        {
            var store = new SqliteSessionStore(workspace);
            await using (var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator))
            {
                await using IElmTextTransport transport = SyntheticElmTranscriptScenario.CreateDefaultTransport(chunkSize: 9);
                await session.ConnectAsync(transport);
                var source = session.CreateRecordingSource(ElmOperationPolicy.PolledMeasurementOperations, TimeSpan.Zero, maxCycles: 1, onObservation: null);
                await RecordingCoordinator.RecordAsync(source, store, sessionId: "sim-elm-summary-test");
            }

            using var output = new StringWriter();
            using var error = new StringWriter();
            int code = CommandDispatcher.Run(["summary", "--workspace", workspace, "--session", "sim-elm-summary-test"], output, error);

            Assert.Multiple(() =>
            {
                Assert.That(code, Is.EqualTo(ExitCodes.Success), error.ToString());
                Assert.That(output.ToString(), Does.Contain("simulator").And.Contain("P0301").And.Contain("Permanent codes: NOT fully read"));
                Assert.That(output.ToString(), Does.Not.Contain(workspace));
            });
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(workspace, recursive: true);
        }
    }
}
