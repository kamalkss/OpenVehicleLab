using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Can;

namespace OpenVehicleLab.Desktop.Tests.Can;

/// <summary>Stepping through the recorded synthetic demo: 13 stored frame records, two of them unreadable and one error frame.</summary>
[TestFixture]
public sealed class CanByIdModelTests
{
    private string _root = string.Empty;
    private CanFrameProjection _projection = null!;

    [OneTimeSetUp]
    public async Task Record()
    {
        _root = Path.Combine(Path.GetTempPath(), $"ovl-can-byid-{Guid.NewGuid():N}");
        string session = await DesktopSessionService.RecordSyntheticCanSessionAsync(_root);
        _projection = await DesktopSessionService.OpenCanFramesReadOnlyAsync(_root, session);
    }

    [OneTimeTearDown]
    public void RemoveWorkspace() => Directory.Delete(_root, recursive: true);

    [Test]
    public void ALoadedRecordingIsShownAtItsEnd()
    {
        CanByIdModel model = Loaded();

        Assert.That((model.Position, model.RowCount), Is.EqualTo((13, 13)));
        Assert.That(model.Rows.Select(r => r.IdText), Is.EqualTo("0x100 0x00000100 0x200 0x300 0x400".Split(' ')));
        Assert.That(Describe(model, 0x100, false), Is.EqualTo("3 of 3: 00▼ 00▼"));
        Assert.That(Describe(model, 0x100, true), Is.EqualTo("2 of 2: 03 41 0C 7F"));
        Assert.That(Describe(model, 0x400, false), Is.EqualTo("2 of 2: 22▲"));
        Assert.That(model.Rows.Single(r => r.Key.CanId == 0x200).Format, Is.EqualTo("STD + 1 RTR"));
    }

    [Test]
    public void SteppingShowsWhatWasKnownAtThatFrame()
    {
        CanByIdModel model = Loaded();

        Assert.That(model.MoveTo(1), Is.True);
        Assert.That(Describe(model, 0x100, false), Is.EqualTo("1 of 3: FE FF"));
        Assert.That(model.Rows, Has.Count.EqualTo(1));
        Assert.That(model.MoveTo(3), Is.True);
        Assert.That(Describe(model, 0x100, false), Is.EqualTo("2 of 3: FF▲ FF"));
        Assert.That(model.MoveTo(2), Is.True);
        Assert.That(Describe(model, 0x100, false), Is.EqualTo("1 of 3: FE FF"), "a step back forgets the later frame");
        Assert.That(model.PositionText, Does.Contain("frame record 2 of 13").And.Contain("append index").And.Contain("0x00000100"));
    }

    [Test]
    public void ThePositionStaysInsideTheRecording()
    {
        CanByIdModel model = Loaded();

        Assert.That(model.MoveTo(99), Is.False);
        Assert.That(model.MoveTo(-5), Is.True);
        Assert.That(model.Position, Is.EqualTo(1));
        Assert.That(model.MoveTo(0), Is.False);
    }

    [Test]
    public void AnUnreadableRecordIsNamedAndMakesOnlyTheRatesAroundItIncomplete()
    {
        CanByIdModel model = Loaded();
        Assert.That(model.Rows.Single(r => r.Key == new CanIdKey(1, 0x100, false)).RateText, Is.EqualTo("100 Hz"));
        Assert.That(model.Rows.Single(r => r.Key.CanId == 0x400).RateText, Does.Contain("incomplete"));

        model.MoveTo(9);
        Assert.That(model.PositionText, Does.Contain("not a readable frame"));
    }

    [Test]
    public void WithoutARecordingThereIsNothing()
    {
        var model = new CanByIdModel();
        Assert.That((model.Rows.Count, model.RowCount, model.Position, model.MoveTo(1)), Is.EqualTo((0, 0, 0, false)));
        CanByIdModel loaded = Loaded();
        loaded.Load(null);
        Assert.That((loaded.Rows.Count, loaded.RowCount), Is.EqualTo((0, 0)));
    }

    private CanByIdModel Loaded()
    {
        var model = new CanByIdModel();
        model.Load(_projection);
        return model;
    }

    private static string Describe(CanByIdModel model, uint id, bool extended)
    {
        CanIdRow row = model.Rows.Single(r => r.Key == new CanIdKey(1, id, extended));
        return $"{row.CountText}: {string.Join(' ', row.Bytes.Select(b => b.Text))}";
    }
}
