using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.GuidedTests;

/// <param name="WhyInconclusive">Null when the test was done as described. It never says that a car is well or not.</param>
/// <param name="Marks">Only for a test that ends at a value: one mark each minute, and the last one.</param>
public sealed record GuidedTestResult(
    string TestId,
    string CarId,
    DateTimeOffset RecordedUtc,
    string? WhyInconclusive,
    ImmutableArray<GuidedStepResult> Steps,
    ImmutableArray<GuidedMark> Marks);
