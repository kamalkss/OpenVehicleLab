using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class ChartWindowTests
{
    private static readonly long[] Ticks = [10, 20, 30, 40, 50, 60, 70, 80, 90, 100];

    [TestCase(null, 6)]
    [TestCase(0L, 0)]
    [TestCase(50L, 2)]
    [TestCase(100L, 6)]
    [TestCase(9999L, 6)]
    public void TheWindowIsTheNewestUnlessATimeAsksForAnotherPart(long? around, int start) =>
        Assert.That(SignalChartProjection.WindowStart(Ticks, 4, around), Is.EqualTo(start));

    [Test]
    public void ShortHistoriesStartAtTheBeginning() => Assert.That(SignalChartProjection.WindowStart(Ticks, 500, 30), Is.Zero);
}
