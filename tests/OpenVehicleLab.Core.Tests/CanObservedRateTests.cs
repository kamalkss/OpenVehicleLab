using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests;

[TestFixture]
public sealed class CanObservedRateTests
{
    [Test]
    public void ThreeFramesTenMillisecondsApartAreOneHundredHertz()
    {
        CanObservedRate rate = CanObservedRate.Compute(3, 0, 20_000, 1_000_000, incomplete: false, incompleteReason: null);

        Assert.That(rate.State, Is.EqualTo(CanRateState.Measured));
        Assert.That(rate.Hertz, Is.EqualTo(100.0).Within(1e-9));
    }

    [TestCase(0L, 0L, 0L, 1_000_000L)]
    [TestCase(1L, 0L, 10L, 1_000_000L)]
    [TestCase(2L, 5L, 5L, 1_000_000L)]
    [TestCase(2L, 10L, 5L, 1_000_000L)]
    [TestCase(2L, 0L, 10L, 0L)]
    public void UnusableInputsGiveUnknownNeverZero(long count, long first, long last, long frequency)
    {
        CanObservedRate rate = CanObservedRate.Compute(count, first, last, frequency, incomplete: false, incompleteReason: null);

        Assert.That(rate.State, Is.EqualTo(CanRateState.Unknown));
        Assert.That(rate.Hertz, Is.Null);
        Assert.That(rate.Reason, Is.Not.Empty);
    }

    [Test]
    public void GapInsideTheSpanMakesTheRateIncomplete()
    {
        CanObservedRate rate = CanObservedRate.Compute(2, 0, 10_000, 1_000_000, incomplete: true, incompleteReason: "gap");

        Assert.That(rate.State, Is.EqualTo(CanRateState.Incomplete));
        Assert.That(rate.Hertz, Is.EqualTo(100.0).Within(1e-9));
        Assert.That(rate.Reason, Is.EqualTo("gap"));
    }
}
