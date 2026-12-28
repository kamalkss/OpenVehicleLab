namespace OpenVehicleLab.Core.Diagnostics.Baselines;

/// <summary>
/// What is usual in the healthy recordings. <paramref name="Median"/>, <paramref name="Q1"/>, <paramref name="Q3"/>,
/// <paramref name="Iqr"/> and <paramref name="Mad"/> come from one median per recording, with linear interpolation.
/// <paramref name="P5"/> and <paramref name="P95"/> come from all readings, where every recording has the same total weight,
/// so a long recording does not count more than a short one. They are always a value that was really read.
/// </summary>
/// <param name="Mad">Median distance of the recording medians from <paramref name="Median"/>.</param>
public sealed record BaselineEnvelope(
    int BaselineSessionCount,
    int TotalBaselineSamples,
    decimal Median,
    decimal Q1,
    decimal Q3,
    decimal Iqr,
    decimal Mad,
    decimal P5,
    decimal P95,
    decimal ObservedMin,
    decimal ObservedMax);
