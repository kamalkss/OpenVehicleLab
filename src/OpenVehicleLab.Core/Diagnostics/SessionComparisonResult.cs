namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Result of comparing the same physical diagnostic signal across two separate recorded sessions.</summary>
public sealed record SessionComparisonResult(
    bool IsComparable,
    string SignalId,
    string DisplayName,
    string Unit,
    string SessionALabel,
    string SessionBLabel,
    SignalSummaryStatistics? StatsA,
    SignalSummaryStatistics? StatsB,
    double? SampleMeanDeltaBMinusA,
    double? MinDeltaBMinusA,
    double? MaxDeltaBMinusA,
    DualSignalChartProjection? ChartProjection,
    string AlignmentDisclosure,
    string? IncompatibilityReason);
