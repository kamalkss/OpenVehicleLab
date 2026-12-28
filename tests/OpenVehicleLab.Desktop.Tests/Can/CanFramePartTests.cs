using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Tests.Can;

/// <summary>A recording longer than one block of rows can still be looked at from end to end.</summary>
[TestFixture]
public sealed class CanFramePartTests
{
    private string _workspace = null!;

    [SetUp]
    public void SetUp() => _workspace = Directory.CreateTempSubdirectory("ovl-frame-parts").FullName;

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_workspace))
        {
            Directory.Delete(_workspace, recursive: true);
        }
    }

    [Test]
    public async Task NextPreviousAndGoToCrossBlockBoundaries()
    {
        static Task<CanFrameProjection> Open(string workspace, string session, CanFrameProjectionOptions options, CancellationToken ct) =>
            DesktopSessionService.OpenCanFramesReadOnlyAsync(workspace, session, options, ct);

        string sessionId = await DesktopSessionService.RecordSyntheticCanSessionAsync(_workspace);
        CanFrameProjection all = await Open(_workspace, sessionId, new CanFrameProjectionOptions(), CancellationToken.None);
        using var model = new CanFrameViewModel(
            (w, s, ct) => Open(w, s, new CanFrameProjectionOptions { MaxRetainedRows = 4 }, ct),
            static (w, ct) => DesktopSessionService.RecordSyntheticCanSessionAsync(w, ct),
            partOpener: Open,
            blockSize: 4);
        Assert.That(await model.LoadAsync(_workspace, sessionId), Is.True);
        Assert.That(model.TotalRows, Is.EqualTo(all.Rows.Count));

        Assert.That(await model.NextPageAsync(), Is.True);
        Assert.That(model.FirstShownRow, Is.EqualTo(5));
        Assert.That(model.Page[0].AppendIndex, Is.EqualTo(all.Rows[4].AppendIndex));

        Assert.That(await model.PreviousPageAsync(), Is.True);
        Assert.That(model.FirstShownRow, Is.EqualTo(1));
        Assert.That(model.CanGoPrevious, Is.False);

        CanFrameRow last = all.Rows[^1];
        string message = await model.GoToAsync(last.AppendIndex.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.That(message, Does.StartWith("Showing"));
        Assert.That(model.Detail, Is.Not.Null);
        Assert.That(model.CanGoNext, Is.False);
    }
}
