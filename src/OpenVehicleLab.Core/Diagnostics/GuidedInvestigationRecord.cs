namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Atomic bounded JSON record saving guided diagnostic investigation progress without altering SQLite evidence.</summary>
public sealed record GuidedInvestigationRecord(
    string FormatVersion,
    string FaultCode,
    string ReportingEcu,
    string SessionId,
    string VehicleProfileId,
    string VehicleContextSummary,
    string KnowledgeVersion,
    string DefinitionVersion,
    IReadOnlyList<long> LinkedAppendIndices,
    IReadOnlyList<GuidedHypothesisResultEntry> Hypotheses,
    string ConclusionNote,
    int Revision,
    string SavedUtc,
    IReadOnlyList<string>? RelatedSessionIds = null)
{
    public const string SupportedFormatVersion = "ovl.guided-investigation.v1";
}
