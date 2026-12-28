using NUnit.Framework;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Tests.Time;

[TestFixture]
public sealed class ClockModelTests
{
    [Test]
    public void ClockArithmeticComputesSameSegmentDeltaAndRejectsCrossSegmentSubtraction()
    {
        var t1 = new ClockTimestamp(1, 1_000);
        var t2 = new ClockTimestamp(1, 2_500);
        var otherSegment = new ClockTimestamp(2, 3_000);
        Assert.That(ClockArithmetic.DeltaTicks(t1, t2), Is.EqualTo(1_500));
        Assert.Throws<InvalidOperationException>(() =>
            ClockArithmetic.DeltaTicks(t1, otherSegment)
        );
        Assert.Throws<OverflowException>(() =>
            ClockArithmetic.DeltaTicks(
                new ClockTimestamp(1, long.MinValue),
                new ClockTimestamp(1, 10)
            )
        );
        Assert.Throws<ArgumentException>(() => ClockArithmetic.DeltaTicks(default, t2));
    }

    [Test]
    public void FreshnessEvaluatorEnforcesThresholdBoundariesAndSegmentCompatibility()
    {
        var obs = new ClockTimestamp(1, 1_000);
        Assert.That(
            FreshnessEvaluator.Evaluate(obs, new ClockTimestamp(1, 1_000), maxAgeTicks: 500),
            Is.EqualTo(Freshness.Fresh)
        );
        Assert.That(
            FreshnessEvaluator.Evaluate(obs, new ClockTimestamp(1, 1_500), maxAgeTicks: 500),
            Is.EqualTo(Freshness.Fresh)
        );
        Assert.That(
            FreshnessEvaluator.Evaluate(obs, new ClockTimestamp(1, 1_501), maxAgeTicks: 500),
            Is.EqualTo(Freshness.Stale)
        );
        Assert.That(
            FreshnessEvaluator.Evaluate(obs, new ClockTimestamp(2, 1_100), maxAgeTicks: 500),
            Is.EqualTo(Freshness.Indeterminate)
        );
        Assert.That(
            FreshnessEvaluator.Evaluate(obs, new ClockTimestamp(1, 900), maxAgeTicks: 500),
            Is.EqualTo(Freshness.Indeterminate)
        );
        Assert.That(
            FreshnessEvaluator.Evaluate(default, new ClockTimestamp(1, 1_000), maxAgeTicks: 500),
            Is.EqualTo(Freshness.Indeterminate)
        );
    }

    [Test]
    public void ClockSegmentRejectsNonPositiveIdsAndFrequencies()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ClockSegment(0, "sim", "virtual", 1_000)
        );
        Assert.Throws<ArgumentOutOfRangeException>(() => new ClockSegment(1, "sim", "virtual", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ClockSegment(1, "sim", "virtual", 1_000, resolutionTicks: 0)
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ClockSegment(1, "sim", "virtual", 1_000, mappingUncertaintyNs: -1)
        );
    }
}
