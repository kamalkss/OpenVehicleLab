using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.GuidedTests;

/// <summary>A test that the person does in a parked car while the app reads. It asks for no value that a normal reading does not ask for.</summary>
/// <param name="Signals">What is read.</param>
/// <param name="Needs">Without values for this one there is no result.</param>
/// <param name="Start">Checked once, on the first value. Null when any start will do.</param>
/// <param name="WrongStart">Said when <paramref name="Start"/> is not so.</param>
/// <param name="EndsAbove">The test ends when <paramref name="Needs"/> reaches this. Null when it ends by time.</param>
public sealed record GuidedTest(
    string Id,
    string Name,
    string Purpose,
    ImmutableArray<GuidedStep> Steps,
    ImmutableArray<string> Signals,
    string Needs,
    GuidedRange? Start,
    string? WrongStart,
    decimal? EndsAbove)
{
    /// <summary>Offered before the engine is started, not with it running.</summary>
    public bool StartsWithEngineOff { get; init; }
}
