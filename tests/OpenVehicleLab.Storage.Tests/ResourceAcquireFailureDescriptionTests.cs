using NUnit.Framework;
using OpenVehicleLab.Cli.Commands;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>F-FW2: operator-visible failure text for compound acquisition failures (no serial port is ever opened here).</summary>
[TestFixture]
public sealed class ResourceAcquireFailureDescriptionTests
{
    // Mirrors the shape UsbSyntheticAcquisitionWorkflow throws: primary failure + cleanup failure wrapping the real cause.
    private static AggregateException CompoundFailure() =>
        new("Acquisition failed and one or more cleanup operations also failed.",
        [
            new TimeoutException("recorder drain timed out"),
            new InvalidOperationException("Closing the unsuccessful acquisition transport failed.", new IOException("port handle already closed")),
        ]);

    [Test]
    public void BareAggregateMessageHidesWrappedCausesAndIsUnbounded()
    {
        // Precondition documenting the real defect. The audit text said only the generic wrapper was printed, but on
        // .NET 10 AggregateException.Message already lists DIRECT inner messages; what the pre-fix handler (ex.Message)
        // still lost were the wrapped causes (the actual transport error) and nothing bounded its length.
        AggregateException agg = CompoundFailure();
        Assert.That(agg.Message, Does.Contain("recorder drain timed out"));
        Assert.That(agg.Message, Does.Not.Contain("port handle already closed"));
    }

    [Test]
    public void AggregateDescriptionListsEveryInnerMessageAndWrappedCause()
    {
        string text = AcquireCommand.DescribeFailure(CompoundFailure());

        Assert.That(text, Does.StartWith("Acquisition failed and one or more cleanup operations also failed."));
        Assert.That(text, Does.Contain("recorder drain timed out"));
        Assert.That(text, Does.Contain("Closing the unsuccessful acquisition transport failed. <- port handle already closed"));
        Assert.That(text, Does.Not.Contain(" at ").And.Not.Contain("Exception:"), "No type names or stack traces.");
        Assert.That(text.Split("recorder drain timed out"), Has.Length.EqualTo(2), "Inner messages are listed once, not duplicated by the wrapper text.");
    }

    [Test]
    public void NestedAggregatesAreFlattened()
    {
        var nested = new AggregateException("outer", new AggregateException("inner", new IOException("deep cause")));
        Assert.That(AcquireCommand.DescribeFailure(nested), Does.Contain("deep cause"));
    }

    [Test]
    public void NonAggregateExceptionKeepsMessageAndShowsCauseChain()
    {
        string text = AcquireCommand.DescribeFailure(new InvalidOperationException("outer", new IOException("root")));
        Assert.That(text, Is.EqualTo("outer <- root"));
        Assert.That(AcquireCommand.DescribeFailure(new TimeoutException("plain")), Is.EqualTo("plain"));
    }

    [Test]
    public void OutputIsBoundedForManyCausesDeepChainsAndHugeMessages()
    {
        Exception[] many = [.. Enumerable.Range(0, 50).Select(i => (Exception)new IOException($"cause-{i}"))];
        string text = AcquireCommand.DescribeFailure(new AggregateException("wrapper", many));
        Assert.That(text, Does.Contain("cause-7"));
        Assert.That(text, Does.Not.Contain("cause-8"));
        Assert.That(text, Does.Contain("..."));

        Exception deep = new IOException("level-0");
        for (int i = 1; i < 20; i++)
        {
            deep = new IOException($"level-{i}", deep);
        }

        Assert.That(AcquireCommand.DescribeFailure(deep).Split(" <- "), Has.Length.EqualTo(5));
        Assert.That(AcquireCommand.DescribeFailure(new IOException(new string('x', 50_000))).Length, Is.LessThanOrEqualTo(2_003));
    }

    [Test]
    public void EmptyAggregateFallsBackToWrapperMessage() =>
        Assert.That(AcquireCommand.DescribeFailure(new AggregateException("only wrapper")), Does.StartWith("only wrapper"));
}
