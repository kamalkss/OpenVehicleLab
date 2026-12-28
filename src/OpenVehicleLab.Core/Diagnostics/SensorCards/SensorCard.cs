namespace OpenVehicleLab.Core.Diagnostics.SensorCards;

/// <summary>One sensor for a person to read. It holds no judgement: nothing here says whether a value is good or bad.</summary>
/// <param name="Key">The same for the same sensor of the same module, also after new values.</param>
/// <param name="Module">Only given when two modules report the same sensor.</param>
/// <param name="Value">The newest value, or null when there is none.</param>
/// <param name="Unit">Empty for a state in words.</param>
/// <param name="Lowest">Null when nothing was measured, and for a state in words.</param>
/// <param name="Note">What to know before relying on the value.</param>
/// <param name="WhyNoValue">Null when there is a value.</param>
/// <param name="WhyNoGraph">Null when <paramref name="Graph"/> can be drawn.</param>
public sealed record SensorCard(
    string Key,
    string SignalId,
    string Name,
    string? Module,
    SensorGroup Group,
    string? Value,
    string Unit,
    string? Lowest,
    string? Highest,
    string? Note,
    string? WhyNoValue,
    SignalChartProjection Graph,
    string? WhyNoGraph)
{
    /// <summary>The graph of one separate part of the recording. Null for live values, which have only the latest one.</summary>
    public Func<int, SignalChartProjection>? GraphOfPart { get; init; }

    /// <summary>How old the newest value is. Only for live values.</summary>
    public string? Age { get; init; }

    /// <summary>A sensor that had a value keeps its card when the next answer has none.</summary>
    public bool HasReading => Value is not null || Lowest is not null;

    public string FullName => Module is null ? Name : $"{Name}, {Module}";

    public string ValueWithUnit => Value is null ? "no value" : Unit.Length == 0 ? Value : $"{Value} {Unit}";
}
