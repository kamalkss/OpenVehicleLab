namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Structured, traceable technical citation distinguishing code definitions from diagnostic procedures.</summary>
public sealed record DiagnosticSourceReference(
    string Publisher,
    string Title,
    string DocumentOrUrl,
    string RevisionDate,
    string RetrievalDate,
    string Market,
    string Applicability,
    string AccessAndRedistribution,
    string ClaimType,
    string SupportedClaim);
