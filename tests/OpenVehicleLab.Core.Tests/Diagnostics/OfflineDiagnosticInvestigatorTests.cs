using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Tests.Testing;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class OfflineDiagnosticInvestigatorTests
{
    private static readonly string[] ExpectedMatchedCodes = ["P0171", "P0420"];
    [Test]
    public void AllSeventeenIndependentDiagnosticFixtureCasesMatchExpectedOutcomes()
    {
        string fixturePath = Path.Combine(
            TestPaths.FindRepositoryRoot(),
            "fixtures",
            "synthetic",
            "diagnostics-v1",
            "diagnostic_fixtures.json");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(fixturePath));
        JsonElement cases = doc.RootElement.GetProperty("cases");
        Assert.That(cases.GetArrayLength(), Is.EqualTo(17));

        foreach (JsonElement testCase in cases.EnumerateArray())
        {
            string caseId = testCase.GetProperty("id").GetString()!;
            var manualDtcs = new List<string>();
            foreach (JsonElement dtcEl in testCase.GetProperty("manual_dtcs").EnumerateArray())
            {
                manualDtcs.Add(dtcEl.GetString()!);
            }

            var responses = new List<DiagnosticResponseEnvelope>();
            foreach (JsonElement resp in testCase.GetProperty("responses").EnumerateArray())
            {
                string? ecu = resp.GetProperty("source_ecu").GetString();
                byte sid = (byte)resp.GetProperty("service_id").GetInt32();
                string rawHex = resp.GetProperty("raw_hex").GetString()!;
                byte? expectedPid = resp.TryGetProperty("expected_pid", out JsonElement pidEl) && pidEl.ValueKind == JsonValueKind.Number
                    ? (byte)pidEl.GetInt32()
                    : null;
                string? note = resp.TryGetProperty("note", out JsonElement noteEl) ? noteEl.GetString() : null;
                responses.Add(new DiagnosticResponseEnvelope(ecu, sid, rawHex, expectedPid, note));
            }

            DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
                VehicleApplicabilityProfile.Unknown,
                manualDtcs,
                responses,
                sessionOrigin: EvidenceOrigin.Synthetic);

            JsonElement expected = testCase.GetProperty("expected");
            JsonElement expectedDtcs = expected.GetProperty("dtcs");
            Assert.That(report.ReportedDtcs.Length, Is.EqualTo(expectedDtcs.GetArrayLength()), $"DTC count mismatch in {caseId}");
            for (int i = 0; i < report.ReportedDtcs.Length; i++)
            {
                JsonElement expDtc = expectedDtcs[i];
                Assert.That(report.ReportedDtcs[i].DisplayCode, Is.EqualTo(expDtc.GetProperty("code").GetString()), caseId);
                Assert.That(report.ReportedDtcs[i].Namespace.ToString(), Is.EqualTo(expDtc.GetProperty("namespace").GetString()), caseId);
                Assert.That(report.ReportedDtcs[i].StatusCategory.ToString(), Is.EqualTo(expDtc.GetProperty("status").GetString()), caseId);
                Assert.That(report.ReportedDtcs[i].ReportingEcu, Is.EqualTo(expDtc.GetProperty("ecu").GetString()), caseId);
                Assert.That(Convert.ToHexString(report.ReportedDtcs[i].RawBytes.AsSpan()), Is.EqualTo(expDtc.GetProperty("raw_hex").GetString()), caseId);
            }

            string[] actualKnowledgeCodes = report.DtcKnowledgeMatches.Select(k => k.Code).ToArray();
            string[] expectedKnowledgeCodes = expected.GetProperty("knowledge_codes").EnumerateArray().Select(e => e.GetString()!).ToArray();
            Assert.That(actualKnowledgeCodes, Is.EqualTo(expectedKnowledgeCodes), $"Knowledge mismatch in {caseId}");

            JsonElement expectedMeasurements = expected.GetProperty("measurements");
            Assert.That(report.DecodedMeasurements.Length, Is.EqualTo(expectedMeasurements.GetArrayLength()), $"Measurement count mismatch in {caseId}");
            for (int i = 0; i < report.DecodedMeasurements.Length; i++)
            {
                JsonElement expM = expectedMeasurements[i];
                DecodedDiagnosticMeasurement actualM = report.DecodedMeasurements[i];
                Assert.That(actualM.SignalId, Is.EqualTo(expM.GetProperty("signal_id").GetString()), caseId);
                Assert.That(actualM.Availability.ToString(), Is.EqualTo(expM.GetProperty("availability").GetString()), caseId);
                Assert.That(actualM.Validity.ToString(), Is.EqualTo(expM.GetProperty("validity").GetString()), caseId);
                Assert.That(actualM.Unit, Is.EqualTo(expM.GetProperty("unit").GetString()), caseId);

                if (expM.TryGetProperty("query_outcome", out JsonElement qoProp))
                {
                    Assert.That(actualM.QueryOutcome.ToString(), Is.EqualTo(qoProp.GetString()), caseId);
                }

                if (expM.GetProperty("mantissa").ValueKind == JsonValueKind.Null)
                {
                    Assert.That(actualM.Value, Is.Null, caseId);
                }
                else
                {
                    Assert.That(actualM.Value, Is.EqualTo(new FixedPointValue(
                        expM.GetProperty("mantissa").GetInt64(),
                        expM.GetProperty("scale_exponent").GetSByte())), caseId);
                }
            }

            Assert.That(report.MalformedResponses.Length, Is.EqualTo(expected.GetProperty("malformed_count").GetInt32()), $"Malformed count mismatch in {caseId}");

            string[] actualFindingRules = report.CalculatedFindings.Select(f => f.RuleId).ToArray();
            string[] expectedFindingRules = expected.GetProperty("finding_rule_ids").EnumerateArray().Select(e => e.GetString()!).ToArray();
            Assert.That(actualFindingRules, Is.EqualTo(expectedFindingRules), $"Finding mismatch in {caseId}");

            if (expected.TryGetProperty("capability_conflict_count", out JsonElement confProp))
            {
                Assert.That(report.CapabilityConflicts.Length, Is.EqualTo(confProp.GetInt32()), caseId);
            }

            if (expected.TryGetProperty("freeze_frame_dtc", out JsonElement ffDtcProp))
            {
                Assert.That(report.FreezeFrameAssociations.Single().TriggeringDtc?.DisplayCode, Is.EqualTo(ffDtcProp.GetString()), caseId);
            }

            if (expected.TryGetProperty("monitor_status_count", out JsonElement monProp))
            {
                Assert.That(report.MonitorStatuses.Length, Is.EqualTo(monProp.GetInt32()), caseId);
            }

            if (expected.TryGetProperty("service06_count", out JsonElement s06Prop))
            {
                Assert.That(report.MonitorTestResults.Length, Is.EqualTo(s06Prop.GetInt32()), caseId);
            }
        }
    }

    [Test]
    public void CuratedKnowledgeEntriesHaveTraceableCitationsAndOfflineResearchPlanRedactsPrivateData()
    {
        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            ["P0171", "P0420", "P0999", "P1400"],
            responses: null);

        Assert.That(report.DtcKnowledgeMatches.Select(k => k.Code), Is.EqualTo(ExpectedMatchedCodes));
        Assert.That(report.DtcKnowledgeMatches, Has.All.Matches<DiagnosticKnowledgeEntry>(e => e.References.Length >= 2));
        Assert.That(report.DtcKnowledgeMatches[0].References.Select(r => r.ClaimType), Does.Contain("CodeDefinition"));
        Assert.That(report.DtcKnowledgeMatches[0].References.Select(r => r.ClaimType), Does.Contain("DiagnosticProcedure"));
        Assert.That(report.ResearchPlans, Has.Length.EqualTo(4));
        Assert.That(report.ResearchPlans[0].ResearchQuery, Does.Contain("no VIN/registration/location"));
        Assert.That(report.MissingInformation, Has.Some.Contains("P0999"));
        Assert.That(report.MissingInformation, Has.Some.Contains("P1400"));
    }

    [Test]
    public void SensorRulesDoNotMixFreezeFramesAnonymousEcusOrDifferentClockSegments()
    {
        var freezeFrameSamples = Enumerable.Range(0, 4).SelectMany(_ => new[]
        {
            new DiagnosticResponseEnvelope("7E8", 0x02, "42 0C 00 0D 48"),
            new DiagnosticResponseEnvelope("7E8", 0x02, "42 05 00 3C"),
        });
        DiagnosticInvestigationReport ffReport = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown, null, freezeFrameSamples, sessionOrigin: EvidenceOrigin.Synthetic);
        Assert.That(ffReport.CalculatedFindings, Is.Empty);
        Assert.That(ffReport.RuleAssessmentNotes, Has.Some.Contains("NotAssessed"));

        var anonymousSamples = Enumerable.Range(0, 4).SelectMany(_ => new[]
        {
            new DiagnosticResponseEnvelope(null, 0x01, "41 0C 0D 48"),
            new DiagnosticResponseEnvelope(null, 0x01, "41 05 3C"),
        });
        DiagnosticInvestigationReport anonReport = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown, null, anonymousSamples, sessionOrigin: EvidenceOrigin.Synthetic);
        Assert.That(anonReport.CalculatedFindings, Is.Empty);
        Assert.That(anonReport.RuleAssessmentNotes, Has.Some.Contains("lack a named SourceEcu"));

        // Split clock segments (2 samples in segment 1, 2 samples in segment 2) must stay isolated.
        var mixedClock = new List<DiagnosticResponseEnvelope>();
        for (int i = 0; i < 4; i++)
        {
            int segId = i < 2 ? 1 : 2;
            mixedClock.Add(new DiagnosticResponseEnvelope("7E8", 0x01, "41 0C 0D 48",
                EvidenceReference: new DiagnosticEvidenceReference("s", i + 1, segId, 100 + i, i + 1, "7E8", "410C0D48", false)));
            mixedClock.Add(new DiagnosticResponseEnvelope("7E8", 0x01, "41 05 3C",
                EvidenceReference: new DiagnosticEvidenceReference("s", i + 5, segId, 200 + i, i + 5, "7E8", "41053C", false)));
        }
        DiagnosticInvestigationReport mixedReport = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown, null, mixedClock, sessionOrigin: EvidenceOrigin.Synthetic);
        Assert.That(mixedReport.CalculatedFindings, Is.Empty);
        Assert.That(mixedReport.RuleAssessmentNotes, Has.Some.Contains("cross-ECU/clock isolation"));
    }

    [Test]
    public void AbsentResponsesRecordExplicitQueryOutcomesWithoutProvingHealthyVehicle()
    {
        var responses = new DiagnosticResponseEnvelope[]
        {
            new("7E8", 0x01, string.Empty, 0x05, PayloadKind: ObdRawPayloadKind.QueryNoResponse),
            new("7E9", 0x03, string.Empty, null, PayloadKind: ObdRawPayloadKind.QueryTimeout),
            new("7EA", 0x07, string.Empty, null, PayloadKind: ObdRawPayloadKind.QueryNotAttempted),
        };

        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown, null, responses);

        Assert.That(report.QueryOutcomes.ToArray(), Is.EqualTo(new[]
        {
            DiagnosticQueryOutcome.NoResponse,
            DiagnosticQueryOutcome.Timeout,
            DiagnosticQueryOutcome.RequestNotAttempted,
        }));
        Assert.That(report.MissingInformation, Has.Some.Contains("not proof of no fault"));
    }
}
