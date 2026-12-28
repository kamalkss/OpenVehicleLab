namespace OpenVehicleLab.Core.Diagnostics.Trends;

/// <summary>One value of one recording. A recording that did not read the metric has no point, never a zero.</summary>
/// <param name="SubLabel">Keeps apart what must not be joined into one line: a cylinder, a bank, a module or a voltage source.</param>
public sealed record TrendPoint(
    string SessionId,
    DateTimeOffset RecordedUtc,
    TrendMetricKind Metric,
    decimal Value,
    string Unit,
    string SubLabel,
    bool IsPartialSession);
