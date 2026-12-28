namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Explicit non-numeric assessment state for a guided diagnostic investigation hypothesis.</summary>
public enum InvestigationHypothesisStatus
{
    NotAssessed = 0,
    Supported = 1,
    Contradicted = 2,
    Unresolved = 3,
}
