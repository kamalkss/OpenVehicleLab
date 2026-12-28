namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Persisted user hypothesis assessment and note inside a local GuidedInvestigationRecord.</summary>
public sealed record GuidedHypothesisResultEntry(
    string HypothesisId,
    string Title,
    InvestigationHypothesisStatus Status,
    string UserNote);
