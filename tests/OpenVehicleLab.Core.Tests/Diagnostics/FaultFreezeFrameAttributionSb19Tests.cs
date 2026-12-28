using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class FaultFreezeFrameAttributionSb19Tests
{
    [Test]
    public void SyntheticFaultAttributionSeparatesStoredPendingPermanentPerEcuAndLinksFreezeFrameStrictlyToEcuA()
    {
        var responses = new DiagnosticResponseEnvelope[]
        {
            // ECU A (7E8): Stored, Pending, Permanent P0301 + matching Freeze Frame #0
            new("7E8", 0x03, "43010301", EvidenceReference: MakeRef(1, "7E8", "43010301")),
            new("7E8", 0x07, "47010301", EvidenceReference: MakeRef(2, "7E8", "47010301")),
            new("7E8", 0x0A, "4A010301", EvidenceReference: MakeRef(3, "7E8", "4A010301")),
            new("7E8", 0x02, "4202000301", ExpectedParameterId: 0x02, ExpectedFrame: 0, EvidenceReference: MakeRef(4, "7E8", "4202000301")),
            new("7E8", 0x02, "4205007D", ExpectedParameterId: 0x05, ExpectedFrame: 0, EvidenceReference: MakeRef(5, "7E8", "4205007D")),
            new("7E8", 0x02, "420C000FA0", ExpectedParameterId: 0x0C, ExpectedFrame: 0, EvidenceReference: MakeRef(6, "7E8", "420C000FA0")),

            // ECU B (7E9): Same code P0301 (Stored) + P0700 (Pending, Permanent), unavailable freeze frame + timeout + malformed
            new("7E9", 0x03, "43010301", EvidenceReference: MakeRef(7, "7E9", "43010301")),
            new("7E9", 0x07, "47010700", EvidenceReference: MakeRef(8, "7E9", "47010700")),
            new("7E9", 0x0A, "4A010700", EvidenceReference: MakeRef(9, "7E9", "4A010700")),
            new("7E9", 0x02, "7F0212", ExpectedParameterId: 0x02, ExpectedFrame: 0, EvidenceReference: MakeRef(10, "7E9", "7F0212")),
            new("7E9", 0x02, string.Empty, ExpectedParameterId: 0x0C, ExpectedFrame: 0, PayloadKind: ObdRawPayloadKind.QueryTimeout, EvidenceReference: MakeRef(11, "7E9", string.Empty)),
            new("7E9", 0x02, "420500", ExpectedParameterId: 0x05, ExpectedFrame: 0, EvidenceReference: MakeRef(12, "7E9", "420500")),
        };

        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            manualDtcs: null,
            responses,
            sessionId: "sb19-synth-01");

        // 1. Stored, Pending, and Permanent statuses kept separate per ECU.
        Assert.That(report.ReportedDtcs, Has.Length.EqualTo(6));

        ParsedDiagnosticTroubleCode ecuAStored = report.ReportedDtcs.Single(d => d.ReportingEcu == "7E8" && d.StatusCategory == DtcStatusCategory.Stored);
        ParsedDiagnosticTroubleCode ecuAPending = report.ReportedDtcs.Single(d => d.ReportingEcu == "7E8" && d.StatusCategory == DtcStatusCategory.Pending);
        ParsedDiagnosticTroubleCode ecuAPermanent = report.ReportedDtcs.Single(d => d.ReportingEcu == "7E8" && d.StatusCategory == DtcStatusCategory.Permanent);
        ParsedDiagnosticTroubleCode ecuBStored = report.ReportedDtcs.Single(d => d.ReportingEcu == "7E9" && d.StatusCategory == DtcStatusCategory.Stored);
        ParsedDiagnosticTroubleCode ecuBPending = report.ReportedDtcs.Single(d => d.ReportingEcu == "7E9" && d.StatusCategory == DtcStatusCategory.Pending);
        ParsedDiagnosticTroubleCode ecuBPermanent = report.ReportedDtcs.Single(d => d.ReportingEcu == "7E9" && d.StatusCategory == DtcStatusCategory.Permanent);

        Assert.That(ecuAStored.DisplayCode, Is.EqualTo("P0301"));
        Assert.That(ecuAStored.Namespace, Is.EqualTo(DtcNamespace.SaeJ2012Standard));
        Assert.That(ecuAStored.ServiceId, Is.EqualTo((byte)0x03));
        Assert.That(ecuAStored.EvidenceReference?.AppendIndex, Is.EqualTo(1L));

        Assert.That(ecuAPending.DisplayCode, Is.EqualTo("P0301"));
        Assert.That(ecuAPending.ServiceId, Is.EqualTo((byte)0x07));
        Assert.That(ecuAPending.EvidenceReference?.AppendIndex, Is.EqualTo(2L));

        Assert.That(ecuAPermanent.DisplayCode, Is.EqualTo("P0301"));
        Assert.That(ecuAPermanent.ServiceId, Is.EqualTo((byte)0x0A));
        Assert.That(ecuAPermanent.EvidenceReference?.AppendIndex, Is.EqualTo(3L));

        Assert.That(ecuBStored.DisplayCode, Is.EqualTo("P0301"));
        Assert.That(ecuBStored.ServiceId, Is.EqualTo((byte)0x03));
        Assert.That(ecuBStored.EvidenceReference?.AppendIndex, Is.EqualTo(7L));

        Assert.That(ecuBPending.DisplayCode, Is.EqualTo("P0700"));
        Assert.That(ecuBPending.ServiceId, Is.EqualTo((byte)0x07));
        Assert.That(ecuBPending.EvidenceReference?.AppendIndex, Is.EqualTo(8L));

        Assert.That(ecuBPermanent.DisplayCode, Is.EqualTo("P0700"));
        Assert.That(ecuBPermanent.ServiceId, Is.EqualTo((byte)0x0A));
        Assert.That(ecuBPermanent.EvidenceReference?.AppendIndex, Is.EqualTo(9L));

        // 2. Freeze frame linked strictly to ECU A (7E8) only; ECU B (7E9) has no TriggeringDtc link.
        DiagnosticFreezeFrameAssociation ecuAFf = report.FreezeFrameAssociations.Single(a => a.SourceEcu == "7E8");
        Assert.That(ecuAFf.FrameNumber, Is.EqualTo((byte)0));
        Assert.That(ecuAFf.TriggeringDtc?.DisplayCode, Is.EqualTo("P0301"));
        Assert.That(ecuAFf.FreezeDtcEvidenceReference?.AppendIndex, Is.EqualTo(4L));
        Assert.That(ecuAFf.Measurements.Where(m => m.Validity == SampleValidity.Valid), Has.Exactly(2).Items);

        DiagnosticFreezeFrameAssociation ecuBFf = report.FreezeFrameAssociations.Single(a => a.SourceEcu == "7E9");
        Assert.That(ecuBFf.TriggeringDtc, Is.Null);
        Assert.That(ecuBFf.FreezeDtcEvidenceReference, Is.Null);
        Assert.That(ecuBFf.Measurements, Has.All.Matches<DecodedDiagnosticMeasurement>(m => m.Validity is SampleValidity.Invalid or SampleValidity.Missing && m.Value is null));

        // 3. GuidedInvestigationEvaluator must never cross-bind 7E8's freeze frame to 7E9's P0301,
        // and must leave diagnostic hypotheses unconfirmed.
        GuidedInvestigationEvaluation evalA = GuidedInvestigationEvaluator.Evaluate(ecuAStored, report);
        GuidedInvestigationEvaluation evalB = GuidedInvestigationEvaluator.Evaluate(ecuBStored, report);

        Assert.That(evalA.FreezeFrameSummaries, Has.Some.Contains("7E8").And.Some.Contains("P0301"));
        Assert.That(evalB.FreezeFrameSummaries, Has.None.Contains("7E8"));
        Assert.That(evalB.FreezeFrameSummaries, Has.None.Contains("linked to P0301"));
        Assert.That(evalB.FreezeFrameSummaries, Has.Some.Contains("7E9").And.Some.Contains("[DTC association unconfirmed]"));
        Assert.That(evalA.Hypotheses, Is.Not.Empty);
        Assert.That(evalA.Hypotheses.All(h => h.SuggestedStatus is InvestigationHypothesisStatus.NotAssessed or InvestigationHypothesisStatus.Supported or InvestigationHypothesisStatus.Contradicted or InvestigationHypothesisStatus.Unresolved), Is.True);
        Assert.That(evalA.CurrentConclusionSummary, Does.Contain("UNRESOLVED").Or.Contain("not confirmed").IgnoreCase);
        Assert.That(evalA.ExplicitLimitations, Has.Some.Contains("not").Or.Some.Contains("hypothesis"));
    }

    [Test]
    public void TimeoutAndMalformedFreezeFrameNeverReplaceWithZeroOrImplyFaultAbsence()
    {
        var responses = new DiagnosticResponseEnvelope[]
        {
            new("7E9", 0x02, string.Empty, ExpectedParameterId: 0x0C, ExpectedFrame: 0, PayloadKind: ObdRawPayloadKind.QueryTimeout, EvidenceReference: MakeRef(1, "7E9", string.Empty)),
            new("7E9", 0x02, "420500", ExpectedParameterId: 0x05, ExpectedFrame: 0, EvidenceReference: MakeRef(2, "7E9", "420500")),
            new("7E9", 0x02, "7F0212", ExpectedParameterId: 0x02, ExpectedFrame: 0, EvidenceReference: MakeRef(3, "7E9", "7F0212")),
        };

        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            manualDtcs: null,
            responses,
            sessionId: "sb19-timeout-malformed");

        // No zero-value PID replacement.
        Assert.That(report.DecodedMeasurements.Any(m => m.Value is { IsInitialized: true, Mantissa: 0 }), Is.False);
        Assert.That(report.DecodedMeasurements, Has.All.Matches<DecodedDiagnosticMeasurement>(m => m.Value is null && m.Validity is SampleValidity.Invalid or SampleValidity.Missing));

        // Explicit timeout and malformed outcomes + no implied fault absence.
        Assert.That(report.QueryOutcomes, Does.Contain(DiagnosticQueryOutcome.Timeout));
        Assert.That(report.QueryOutcomes, Does.Contain(DiagnosticQueryOutcome.MalformedResponse));
        Assert.That(report.QueryOutcomes, Does.Contain(DiagnosticQueryOutcome.UnsupportedOperation));
        Assert.That(report.MissingInformation, Has.Some.Contains("Timeout").And.Some.Contains("not proof of no fault"));
        Assert.That(report.MalformedResponses, Is.Not.Empty);
        Assert.That(report.ObservedRawResponses.All(r => r.ServiceId != 0x04), Is.True);
    }

    private static DiagnosticEvidenceReference MakeRef(long appendIndex, string ecu, string rawHex) =>
        new("sb19-synth-01", appendIndex, 1, appendIndex * 25_000, appendIndex, ecu, rawHex, IsManualInput: false);
}
