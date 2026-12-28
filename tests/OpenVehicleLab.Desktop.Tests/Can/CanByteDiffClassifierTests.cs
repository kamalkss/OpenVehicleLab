using NUnit.Framework;
using OpenVehicleLab.Desktop.Can;

namespace OpenVehicleLab.Desktop.Tests.Can;

[TestFixture]
public sealed class CanByteDiffClassifierTests
{
    private const CanByteChange Same = CanByteChange.Unchanged;
    private const CanByteChange Up = CanByteChange.Increased;
    private const CanByteChange Down = CanByteChange.Decreased;
    private const CanByteChange New = CanByteChange.Added;

    [TestCase("00", "00", Same)]
    [TestCase("FF", "FF", Same)]
    [TestCase("00", "01", Up)]
    [TestCase("7F", "80", Up)]
    [TestCase("FF", "00", Down)]
    [TestCase("80", "7F", Down)]
    public void OneByteIsComparedAsAnUnsignedNumber(string before, string now, CanByteChange expected) =>
        Assert.That(Changes(before, now), Is.EqualTo(new[] { expected }));

    [Test]
    public void EveryByteIsJudgedOnItsOwn() =>
        Assert.That(Changes("10 20 30", "10 21 2F"), Is.EqualTo(new[] { Same, Up, Down }));

    [Test]
    public void ALongerFrameMarksTheExtraBytesAsNewAndNeverAsIncreased() =>
        Assert.That(Changes("10", "11 05 00"), Is.EqualTo(new[] { Up, New, New }));

    [Test]
    public void AShorterFrameShowsOnlyTheBytesItHas()
    {
        Assert.That(Changes("10 20 30", "10"), Is.EqualTo(new[] { Same }));
        Assert.That(Changes("10 20 30", ""), Is.Empty);
    }

    [Test]
    public void TheFirstFrameHasNothingToCompareWith()
    {
        CanByteCell[] cells = [.. CanByteDiffClassifier.Classify([], Convert.FromHexString("0005"), hasPrevious: false)];

        Assert.That(cells.Select(c => c.Change), Is.All.EqualTo(CanByteChange.First));
        Assert.That(cells.Select(c => c.Text), Is.EqualTo("00 05".Split(' ')));
    }

    [Test]
    public void EveryChangeHasASymbolAndWordsAndNotOnlyAColour()
    {
        CanByteCell[] cells = [.. CanByteDiffClassifier.Classify(Convert.FromHexString("102030"), Convert.FromHexString("10212F05"), hasPrevious: true)];

        Assert.That(cells.Select(c => c.Text), Is.EqualTo("10 21▲ 2F▼ 05+".Split(' ')));
        Assert.That(cells.Select(c => c.AccessibleName), Is.EqualTo(
            "byte 1: 10, unchanged|byte 2: 21, higher than before|byte 3: 2F, lower than before|byte 4: 05, not in the frame before".Split('|')));
    }

    private static CanByteChange[] Changes(string before, string now) =>
        [.. CanByteDiffClassifier.Classify(Bytes(before), Bytes(now), hasPrevious: true).Select(static c => c.Change)];

    private static byte[] Bytes(string hex) => Convert.FromHexString(hex.Replace(" ", string.Empty, StringComparison.Ordinal));
}
