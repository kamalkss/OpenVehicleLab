using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>CAR-51: the rate shown is measured from the replies themselves. Times are in microseconds.</summary>
[TestFixture]
public sealed class ReadingRateTests
{
    [Test]
    public void ItIsUnknownUntilTwoRepliesAndThenMeasuresTheLastTwenty()
    {
        var rate = new ReadingRate();
        Assert.That(rate.PerSecond, Is.Null);
        rate.Add(0);
        Assert.That(rate.PerSecond, Is.Null);
        rate.Add(500_000);
        Assert.That(rate.PerSecond, Is.EqualTo(2.0));

        for (int i = 1; i <= 30; i++)
        {
            rate.Add(500_000 + (i * 100_000));
        }

        Assert.That(rate.PerSecond, Is.EqualTo(10.0).Within(0.001));
        rate.Clear();
        Assert.That(rate.PerSecond, Is.Null);
    }

    [Test]
    public void TwoModulesAnsweringOneRequestCountAsOneReading()
    {
        var rate = new ReadingRate();
        foreach (long ticks in Ticks)
        {
            rate.Add(ticks);
        }

        Assert.That(rate.PerSecond, Is.EqualTo(2.0).Within(0.001));
    }

    private static readonly long[] Ticks = [0, 0, 500_000, 500_000, 1_000_000, 1_000_000];
}
