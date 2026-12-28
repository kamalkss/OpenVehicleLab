namespace OpenVehicleLab.Desktop;

/// <summary>Deterministic measurement comparison metric row comparing Session A vs Session B.</summary>
public sealed record SessionStatRow(
    string Metric,
    string SessionAValue,
    string SessionBValue,
    string DeltaBMinusA);
