using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Structured offline diagnostic report separating observed raw responses, reported DTCs,
/// capability discovery, freeze-frame associations, knowledge references, calculated findings,
/// missing evidence, and explicit limitations.
/// </summary>
public sealed record DiagnosticInvestigationReport(
    VehicleApplicabilityProfile VehicleProfile,
    ImmutableArray<DiagnosticResponseEnvelope> ObservedRawResponses,
    ImmutableArray<ParsedDiagnosticTroubleCode> ReportedDtcs,
    ImmutableArray<DiagnosticKnowledgeEntry> DtcKnowledgeMatches,
    ImmutableArray<DecodedDiagnosticMeasurement> DecodedMeasurements,
    ImmutableArray<string> MalformedResponses,
    ImmutableArray<DiagnosticAnomalyFinding> CalculatedFindings,
    ImmutableArray<string> MissingInformation,
    ImmutableArray<string> FurtherInvestigation,
    ImmutableArray<string> ExplicitLimitations,
    string? SessionId = null,
    string? EvidenceDigest = null,
    ImmutableArray<ObdCapabilitySummary> CapabilitySummaries = default,
    ImmutableArray<ObdCapabilityConflict> CapabilityConflicts = default,
    ImmutableArray<DiagnosticFreezeFrameAssociation> FreezeFrameAssociations = default,
    ImmutableArray<ObdMonitorStatus> MonitorStatuses = default,
    ImmutableArray<ObdMonitorTestResult> MonitorTestResults = default,
    ImmutableArray<DiagnosticResearchPlan> ResearchPlans = default,
    ImmutableArray<DiagnosticQueryOutcome> QueryOutcomes = default,
    ImmutableArray<string> RuleAssessmentNotes = default,
    bool IsPartialAnalysis = false,
    string? PartialAnalysisReason = null,
    ImmutableArray<ObdFuelSystemStatus> FuelSystemStatuses = default,
    ImmutableArray<ObdOxygenSensorReading> OxygenSensorReadings = default,
    ImmutableArray<ClockSegment> ClockSegments = default,
    ImmutableArray<long> LossGapAppendIndices = default,
    ImmutableArray<ImportedMeasurementObservation> ImportedMeasurements = default,
    int TotalPersistedSampleCount = 0,
    string? AcquisitionSummary = null,
    VehicleDefinitionValidationResult? VehicleDefinitionValidation = null,
    int AnalysisWindowStart = 0,
    int AnalysisWindowMaxSamples = DiagnosticSessionReplay.MaxImportedMeasurements,
    ImmutableArray<ObdCalibrationId> CalibrationIds = default,
    DerivedSignalEvaluationResult? DerivedSignals = null,
    ProductionRuleEvaluationResult? ProductionRules = null,
    int ExcludedMalformedAdapterReplyCount = 0,
    ImmutableArray<Derived.AdapterVoltageReading> AdapterVoltages = default,
    int InvalidAdapterVoltageCount = 0)
{
    /// <summary>Damaged adapter replies are left out of the values. They do not make the analysis partial.</summary>
    public string? DamagedRepliesNote => ExcludedMalformedAdapterReplyCount switch
    {
        0 => null,
        1 => "1 damaged adapter reply was kept as raw evidence and excluded from values.",
        int count => string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{count} damaged adapter replies were kept as raw evidence and excluded from values."),
    };

    /// <summary>Saved values and extended records of fault codes. They are not live values.</summary>
    public ImmutableArray<UdsDtcRecord> DtcRecords { get; init; } = [];

    /// <summary>Raw CAN frames counted in the recording, or null when it holds none. Never their data.</summary>
    public Topology.PassiveBusSummary? PassiveBus { get; init; }

    /// <summary>What came back for each question in the recording. Null when the report was not made from a recording.</summary>
    public RecordedAnswers? Answers { get; init; }

    /// <summary>Moments marked while recording, in the order they were saved.</summary>
    public ImmutableArray<SessionEventBookmark> Bookmarks { get; init; } = [];
}
