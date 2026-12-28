using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Replay;

namespace OpenVehicleLab.Desktop.Tests.Replay;

[TestFixture]
public sealed class MultiTraceSelectionModelTests
{
    private DiagnosticInvestigationReport _report = null!;
    private DiagnosticSensorCatalogRow[] _rows = null!;

    [OneTimeSetUp]
    public void Record()
    {
        _report = ReplayRecording.Report();
        _rows = ReplayRecording.Rows(_report);
    }

    private DiagnosticSensorCatalogRow Row(byte pid) => ReplayRecording.Row(_rows, pid);

    [Test]
    public void NoMoreThanFourSensorsCanBePinned()
    {
        var model = new MultiTraceSelectionModel();
        bool[] pinned = [.. new byte[] { 0x0C, 0x05, 0x0D, 0x11, 0x04 }.Select(pid => model.Pin(Row(pid)))];

        Assert.That(pinned, Is.EquivalentTo("True True True True False".Split(' ').Select(bool.Parse)));
        Assert.That(model.Traces(Row(0x04)), Is.EqualTo(new[] { Row(0x04) }).AsCollection, "a fifth sensor is shown on its own");
        Assert.That(model.Status(Row(0x04)), Does.Contain("4"));
    }

    [Test]
    public void OneSensorFallsBackToTheSingleChart()
    {
        var model = new MultiTraceSelectionModel();
        model.Pin(Row(0x0C));

        Assert.That(model.IsComparing(Row(0x0C)), Is.False);
        Assert.That(model.IsComparing(Row(0x05)), Is.True, "the selected sensor joins the pinned one");
    }

    [Test]
    public void TracesShareOneTimeAxisWithBookmarksOfTheSegment()
    {
        var model = new MultiTraceSelectionModel();
        model.Pin(Row(0x0C));
        var mark = new SessionEventBookmark(1, 1, 2_000_000, 2.0, EventBookmarkKind.ManualMark, "Marked by hand", null);
        var other = mark with { ClockSegmentId = 2, Tag = "Other clock" };

        MultiSignalChartProjection chart = model.Build(_report with { Bookmarks = [mark, other] }, Row(0x05), clockSegmentId: 1);

        Assert.That(chart.UnavailableReason, Is.Null);
        Assert.That(chart.Traces, Has.Length.EqualTo(2));
        Assert.That(chart.Markers.Select(static m => m.Label), Is.EquivalentTo("Marked by hand".Split('|')));
    }

    [Test]
    public void AClockSegmentThatNotEveryTraceHasIsRefused()
    {
        var model = new MultiTraceSelectionModel();
        model.Pin(Row(0x0C));

        MultiSignalChartProjection chart = model.Build(_report, Row(0x05), clockSegmentId: 2);

        Assert.That(chart.UnavailableReason, Does.Contain("segment 2"));
    }

    [Test]
    public void TracesOfAnotherRecordingAreForgotten()
    {
        var model = new MultiTraceSelectionModel();
        model.Follow("a", _rows);
        model.Pin(Row(0x0C));
        model.Follow("a", _rows);
        Assert.That(model.Pinned, Has.Count.EqualTo(1));

        model.Follow("b", _rows);

        Assert.That(model.Pinned, Is.Empty);
    }
}
