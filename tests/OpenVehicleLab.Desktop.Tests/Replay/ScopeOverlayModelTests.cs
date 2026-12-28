using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics.Scope;
using OpenVehicleLab.Desktop.Replay;

namespace OpenVehicleLab.Desktop.Tests.Replay;

/// <summary>An invented oscilloscope export placed by hand on a recording's clock.</summary>
[TestFixture]
public sealed class ScopeOverlayModelTests
{
    private const long Hz = 1_000_000;

    private string _path = string.Empty;

    [SetUp]
    public void WriteCapture()
    {
        _path = Path.Combine(Path.GetTempPath(), "ovl-scope-" + Guid.NewGuid().ToString("N") + ".csv");
        File.WriteAllText(_path, "Time (s),A (V),B (A)\n0,1.5,0.1\n0.5,,0.2\n1,not-a-number,0.3\n60,9,0.4\n");
    }

    [TearDown]
    public void DeleteCapture() => File.Delete(_path);

    [Test]
    public void TheLimitationIsAlwaysStated()
    {
        Assert.That(ScopeOverlayModel.Limitation, Is.EqualTo(ScopeSessionAligner.Limitation));
    }

    [Test]
    public void ChannelsAreSummarisedWithoutCountingGapsAsZero()
    {
        var model = new ScopeOverlayModel();

        Assert.That(model.Load(_path, clockSegmentId: 1), Is.True);

        ScopeChannelSummary a = model.Channels[0];
        Assert.That((a.Minimum, a.Maximum, a.Valid, a.Invalid, a.Missing), Is.EqualTo(("1.5 V", "9 V", 2, 1, 1)));
    }

    [Test]
    public void SamplesAroundThePlayheadKeepTheirValidity()
    {
        var model = new ScopeOverlayModel();
        model.Load(_path, clockSegmentId: 1);

        ScopeAlignedRow[] rows = [.. model.RowsAround(1, Hz / 2, Hz)];

        Assert.That(rows.Select(static r => r.Values), Is.EqualTo("A 1.5 V   B 0.1 A|A Missing   B 0.2 A|A Invalid   B 0.3 A".Split('|')).AsCollection);
    }

    [Test]
    public void TheOffsetMovesTheCaptureAndAnOffsetOutOfRangeIsRefused()
    {
        var model = new ScopeOverlayModel();
        model.Load(_path, clockSegmentId: 1);

        Assert.That(model.TrySetOffset("10", clockSegmentId: 1), Is.True);
        Assert.That(model.RowsAround(1, 10 * Hz, Hz)[0].ScopeSeconds, Is.EqualTo("0 s"));

        Assert.That(model.TrySetOffset("86401", clockSegmentId: 1), Is.False);
        Assert.That(model.TrySetOffset("soon", clockSegmentId: 1), Is.False);
        Assert.That(model.OffsetSeconds, Is.EqualTo(10m));
        Assert.That(model.StatusText, Does.Contain("86400"));
    }

    [Test]
    public void AnotherClockSegmentShowsNothingAndSaysWhy()
    {
        var model = new ScopeOverlayModel();
        model.Load(_path, clockSegmentId: 1);

        Assert.That(model.RowsAround(2, 0, Hz), Is.Empty);
        Assert.That(model.Mismatch(2), Does.Contain("segment 1"));
    }

    [Test]
    public void ARefusedFileSaysWhyAndClearForgetsTheCapture()
    {
        var model = new ScopeOverlayModel();
        model.Load(_path, clockSegmentId: 1);
        model.Clear();
        Assert.That(model.Channels, Is.Empty);

        File.WriteAllText(_path, "nonsense");

        Assert.That(model.Load(_path, clockSegmentId: 1), Is.False);
        Assert.That(model.Load(_path + ".missing", clockSegmentId: 1), Is.False);
        Assert.That(model.StatusText, Does.Contain("could not be read").And.Not.Contain(Path.GetTempPath()));
    }
}
