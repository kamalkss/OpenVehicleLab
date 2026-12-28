using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Several current values asked in one request (ADR 0004 point 15). Nothing here opens anything.</summary>
[TestFixture]
public sealed class MultiPidTests
{
    private static readonly byte[] CutOrder = [0x0C, 0x0D, 0x05];
    private static readonly string[] CutReplies = ["410C1AF8", "410D32", "41057B"];

    [TestCase("010C0D")]
    [TestCase("010C0D05060710")]
    public void TwoToSixLiveValuesMakeARequest(string command)
    {
        Assert.That(ElmOperationPolicy.IsBatchForm(command), Is.True);
    }

    [TestCase("010C")] // one value
    [TestCase("010C0D0506071011")] // seven
    [TestCase("010C0C")] // twice
    [TestCase("01000C")] // "what do you support"
    [TestCase("010C20")]
    [TestCase("010C02")] // not a live value
    [TestCase("010C55")] // one or two bytes, so the reply cannot be cut apart
    [TestCase("04")]
    [TestCase("040C0D")]
    [TestCase("0902")]
    [TestCase("090C0D")]
    [TestCase("020500")]
    [TestCase("010C0")] // odd length
    [TestCase("010C 0D")]
    [TestCase("010C0D\r04")]
    [TestCase("010C\r0D")]
    [TestCase("010c0d")]
    [TestCase("")]
    public void AnythingElseIsNotARequest(string command)
    {
        Assert.That(ElmOperationPolicy.IsBatchForm(command), Is.False);
    }

    [Test]
    public void ABuiltRequestIsApprovedAndOnlyThePolicyCanBuildOne()
    {
        ElmApprovedOperation? batch = ElmOperationPolicy.TryCreateBatch([0x0C, 0x0D]);

        Assert.That(batch, Is.Not.Null);
        Assert.That(batch!.WireCommand, Is.EqualTo("010C0D"));
        Assert.That(ElmOperationPolicy.IsApproved(batch), Is.True);
        Assert.That(ElmOperationPolicy.TryCreateBatch([0x0C]), Is.Null);
        Assert.That(ElmOperationPolicy.TryCreateBatch([0x0C, 0x00]), Is.Null);
        Assert.That(ElmOperationPolicy.TryCreateBatch([0x0C, 0x0D, 0x05, 0x06, 0x07, 0x10, 0x11]), Is.Null);
    }

    [Test]
    public void EveryPolledValueHasAKnownLength()
    {
        Assert.That(
            ElmOperationPolicy.PolledMeasurementOperations.Where(o => !ObdMultiPid.TryGetDataLength(o.ExpectedParameterId!.Value, out _))
                .Select(o => o.WireCommand),
            Is.Empty);
    }

    [Test]
    public void AReplyIsCutIntoOneReplyPerValue()
    {
        byte[] reply = [0x41, 0x0C, 0x1A, 0xF8, 0x0D, 0x32, 0x05, 0x7B];

        Assert.That(ObdMultiPid.TrySplit(reply, CutOrder, out var values), Is.True);
        Assert.That(values.Select(v => v.ParameterId), Is.EqualTo(CutOrder));
        Assert.That(values.Select(v => Convert.ToHexString(v.Payload.AsSpan())), Is.EqualTo(CutReplies));
    }

    [TestCase("410C1AF80D")] // cut off after an item
    [TestCase("410C1A")] // too few bytes
    [TestCase("410C1AF8773200")] // an item nobody asked for
    [TestCase("410C1AF80C1AF8")] // the same item twice
    [TestCase("7F0112")]
    [TestCase("41")]
    [TestCase("")]
    public void AReplyThatDoesNotFitGivesNothing(string hex)
    {
        Assert.That(ObdMultiPid.TrySplit(Convert.FromHexString(hex), CutOrder, out var values), Is.False);
        Assert.That(values, Is.Empty);
    }

    [Test]
    public void RequestsAreSpacedToKeepTheBusQuiet()
    {
        var pacer = new RequestPacer();
        pacer.Note(TimeSpan.FromMilliseconds(100), frames: 8);

        // 8 frames of at most 135 bits at no more than 25 000 bit/s (5 % of 500 000).
        Assert.That(pacer.MinimumSpacing, Is.EqualTo(TimeSpan.FromMilliseconds(43.2)));
    }

    [Test]
    public void SlowerRepliesMakeTheAppWaitLongerAndRecoveryEndsIt()
    {
        var pacer = new RequestPacer();
        for (int i = 0; i < 15; i++)
        {
            pacer.Note(TimeSpan.FromMilliseconds(100), frames: 2);
        }

        Assert.That(pacer.Backoffs, Is.Zero);
        for (int i = 0; i < 15; i++)
        {
            pacer.Note(TimeSpan.FromMilliseconds(400), frames: 2);
        }

        Assert.That(pacer.Backoffs, Is.EqualTo(1));
        Assert.That(pacer.MinimumSpacing, Is.EqualTo(TimeSpan.FromMilliseconds(800)));
        for (int i = 0; i < 15; i++)
        {
            pacer.Note(TimeSpan.FromMilliseconds(100), frames: 2);
        }

        Assert.That(pacer.MinimumSpacing, Is.EqualTo(TimeSpan.FromMilliseconds(10.8)));
    }
}
