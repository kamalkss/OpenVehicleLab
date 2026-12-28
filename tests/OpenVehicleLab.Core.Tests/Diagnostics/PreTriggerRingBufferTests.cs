using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class PreTriggerRingBufferTests
{
    private static readonly int[] LastThree = [5, 6, 7];
    private static readonly string[] WithinSpan = ["b", "c"];

    private static TimeSpan At(int seconds) => TimeSpan.FromSeconds(seconds);

    [Test]
    public void TheOldestLeavesWhenTheBufferIsFullAndIsCounted()
    {
        var buffer = new PreTriggerRingBuffer<int>(3, TimeSpan.FromHours(1));
        for (int i = 1; i <= 7; i++)
        {
            buffer.Add(i, At(i));
        }

        Assert.That(buffer.Snapshot().Select(static e => e.Item), Is.EqualTo(LastThree));
        Assert.That(buffer.EvictedCount, Is.EqualTo(4));
    }

    [Test]
    public void WhatIsOlderThanTheSpanLeaves()
    {
        var buffer = new PreTriggerRingBuffer<string>(100, At(10));
        buffer.Add("a", At(0));
        buffer.Add("b", At(5));
        buffer.Add("c", At(15));

        Assert.That(buffer.Snapshot().Select(static e => e.Item), Is.EqualTo(WithinSpan), "exactly the span old stays");
        Assert.That(buffer.Snapshot()[0].Timestamp, Is.EqualTo(At(5)));
        Assert.That(buffer.EvictedCount, Is.EqualTo(1));
        buffer.Add("d", At(100));
        Assert.That(buffer.Count, Is.EqualTo(1));
        Assert.That(buffer.EvictedCount, Is.EqualTo(3));
    }

    [Test]
    public void ImpossibleBoundsAndTimeGoingBackAreRefused()
    {
        Assert.That(() => new PreTriggerRingBuffer<int>(0, At(1)), Throws.TypeOf<ArgumentOutOfRangeException>());
        Assert.That(() => new PreTriggerRingBuffer<int>(1, TimeSpan.Zero), Throws.TypeOf<ArgumentOutOfRangeException>());
        var buffer = new PreTriggerRingBuffer<int>(2, At(10));
        buffer.Add(1, At(5));
        Assert.That(() => buffer.Add(2, At(4)), Throws.TypeOf<ArgumentOutOfRangeException>());
    }
}
