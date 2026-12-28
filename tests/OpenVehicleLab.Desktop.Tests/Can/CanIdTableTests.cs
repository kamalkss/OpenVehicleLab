using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Can;

namespace OpenVehicleLab.Desktop.Tests.Can;

/// <summary>One row per bus, identifier and identifier width. Ticks are microseconds here and all frames are invented.</summary>
[TestFixture]
public sealed class CanIdTableTests
{
    private const long Mhz = 1_000_000;

    [Test]
    public void BusIdentifierAndWidthEachMakeTheirOwnRow()
    {
        var table = new CanIdTable();
        Add(table, 0, 0x100, "01");
        Add(table, 1, 0x100, "02", extended: true);
        Add(table, 2, 0x100, "03", bus: 2);
        Add(table, 3, 0x100, "05");

        CanIdRow[] rows = [.. table.Rows()];
        Assert.That(rows.Select(r => (r.Key.BusId, r.IdText, r.Format, r.Count)), Is.EqualTo(new[]
        {
            ((ushort)1, "0x100", "STD", 2L),
            ((ushort)1, "0x00000100", "EXT", 1L),
            ((ushort)2, "0x100", "STD", 1L),
        }));
        Assert.That(rows[0].Bytes.Single().Text, Is.EqualTo("05▲"), "compared only with the frame before of the same row");
        Assert.That(rows[1].Bytes.Single().Change, Is.EqualTo(CanByteChange.First));
    }

    [Test]
    public void TheLatestFrameIsComparedWithTheOneBeforeIt()
    {
        var table = new CanIdTable();
        Add(table, 0, 0x100, "10 10");
        Add(table, 1, 0x100, "20 10");
        Add(table, 2, 0x100, "20 0F 01");

        CanIdRow row = table.Rows().Single();
        Assert.That(row.Bytes.Select(b => b.Text), Is.EqualTo("20 0F▼ 01+".Split(' ')));
        Assert.That(row.Dlc, Is.EqualTo(3));
        Assert.That(row.IsLengthChanged, Is.True);
    }

    [Test]
    public void ARemoteRequestIsCountedButNeverReplacesTheData()
    {
        var table = new CanIdTable();
        Add(table, 0, 0x100, "10");
        table.Add(new CanRawEnvelopeV1(1, 0x100, false, isRemoteRequest: true, false, 8, []), 1, 1, Mhz);
        Add(table, 2, 0x100, "11");

        CanIdRow row = table.Rows().Single();
        Assert.That((row.Count, row.RemoteRequests, row.Format), Is.EqualTo((2L, 1L, "STD + 1 RTR")));
        Assert.That(row.Bytes.Single().Text, Is.EqualTo("11▲"));
    }

    [Test]
    public void AnErrorFrameIsNotAnIdentifier()
    {
        var table = new CanIdTable();
        table.Add(new CanRawEnvelopeV1(1, 0, false, false, isErrorFrame: true, 0, []), 1, 0, Mhz);

        Assert.That(table.Rows(), Is.Empty);
    }

    [Test]
    public void RateAndAgeUseTheRecordedClock()
    {
        var table = new CanIdTable();
        for (int i = 0; i <= 10; i++)
        {
            Add(table, i * 10_000, 0x100, "00");
        }

        CanIdRow row = table.Rows().Single();
        Assert.That((row.RateText, row.Activity), Is.EqualTo(("100 Hz", CanIdActivity.Active)));
        Assert.That(row.ActivityText, Is.EqualTo("Active, 0 s ago"));
    }

    [Test]
    public void AnIdentifierThatStopsIsNamedSilentInWords()
    {
        var table = new CanIdTable();
        Add(table, 0, 0x100, "00");
        Add(table, 10_000, 0x100, "00");
        Add(table, 250_000, 0x200, "00");
        Assert.That(Find(table, 0x100).Activity, Is.EqualTo(CanIdActivity.Active), "a short pause is not silence");

        Add(table, 2_010_000, 0x200, "00");
        CanIdRow silent = Find(table, 0x100);
        Assert.That((silent.Activity, silent.ActivityText), Is.EqualTo((CanIdActivity.Silent, "SILENT for 2 s")));
        Assert.That(Find(table, 0x200).Activity, Is.EqualTo(CanIdActivity.Active));
    }

    [Test]
    public void ASlowIdentifierIsNotSilentBetweenItsFrames()
    {
        var table = new CanIdTable();
        Add(table, 0, 0x100, "00");
        Add(table, 1_000_000, 0x100, "00");
        Add(table, 3_500_000, 0x200, "00");

        Assert.That(Find(table, 0x100).Activity, Is.EqualTo(CanIdActivity.Active));
    }

    [Test]
    public void OneFrameGivesNoRateAndNoVerdict()
    {
        var table = new CanIdTable();
        Add(table, 0, 0x100, "00");
        Add(table, 9_000_000, 0x200, "00");

        CanIdRow row = Find(table, 0x100);
        Assert.That((row.Activity, row.ActivityText), Is.EqualTo((CanIdActivity.Unknown, "Seen once, 9 s ago")));
        Assert.That(row.RateText, Does.StartWith("unknown"));
    }

    [Test]
    public void TimesOfTwoClocksAreNeverCompared()
    {
        var table = new CanIdTable();
        Add(table, 0, 0x100, "00");
        Add(table, 10_000, 0x100, "01");
        table.Add(Frame(0x200, "00"), 2, 5, Mhz);

        CanIdRow old = Find(table, 0x100);
        Assert.That((old.Activity, old.ActivityText), Is.EqualTo((CanIdActivity.Unknown, "Not seen since the clock restarted")));

        table.Add(Frame(0x100, "02"), 2, 10, Mhz);
        CanIdRow back = Find(table, 0x100);
        Assert.That((back.Count, back.Bytes.Single().Text), Is.EqualTo((3L, "02▲")));
        Assert.That(back.RateText, Does.StartWith("unknown"), "one frame on the new clock");
    }

    [Test]
    public void SilenceOfTheWholeBusCountsWhileListening()
    {
        var table = new CanIdTable();
        Add(table, 0, 0x100, "00");
        Add(table, 10_000, 0x100, "00");

        Assert.That(table.Rows(TimeSpan.FromSeconds(3)).Single().ActivityText, Is.EqualTo("SILENT for 3 s"));
    }

    [Test]
    public void ARecordingWithLossesSaysSoNextToTheRate()
    {
        var table = new CanIdTable { HasGaps = true };
        Add(table, 0, 0x100, "00");
        Add(table, 10_000, 0x100, "00");

        Assert.That(table.Rows().Single().RateText, Does.StartWith("100 Hz (incomplete"));
    }

    [Test]
    public void TheNumberOfRowsIsBoundedAndTheRestIsCounted()
    {
        var table = new CanIdTable(maxIds: 2);
        Add(table, 0, 0x100, "00");
        Add(table, 1, 0x200, "00");
        Add(table, 2, 0x300, "00");
        Add(table, 3, 0x300, "00");
        Add(table, 4, 0x100, "01");

        Assert.That(table.Rows(), Has.Length.EqualTo(2));
        Assert.That(table.FramesBeyondLimit, Is.EqualTo(2));
        table.Clear();
        Assert.That((table.Rows().Length, table.FramesBeyondLimit), Is.EqualTo((0, 0L)));
    }

    private static CanIdRow Find(CanIdTable table, uint id) => table.Rows().Single(r => r.Key.CanId == id);

    private static void Add(CanIdTable table, long ticks, uint id, string hex, bool extended = false, ushort bus = 1) =>
        table.Add(Frame(id, hex, extended, bus), 1, ticks, Mhz);

    private static CanRawEnvelopeV1 Frame(uint id, string hex, bool extended = false, ushort bus = 1)
    {
        byte[] data = Convert.FromHexString(hex.Replace(" ", string.Empty, StringComparison.Ordinal));
        return new CanRawEnvelopeV1(bus, id, extended, false, false, (byte)data.Length, [.. data]);
    }
}
