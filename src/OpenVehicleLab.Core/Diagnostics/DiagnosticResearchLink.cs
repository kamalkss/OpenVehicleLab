namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Validated HTTPS research destination prepared for explicit user-initiated lookup.</summary>
public sealed record DiagnosticResearchLink(
    string SourceName,
    string Title,
    string MarketScope,
    string AccessPolicy,
    string Url,
    string Caveat);
