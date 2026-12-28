using System.Text;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Export;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class EventBookmarkTests
{
    [TestCase(EventBookmarkKind.ManualMark, null)]
    [TestCase(EventBookmarkKind.StumbleOrHesitation, "at the roundabout")]
    [TestCase(EventBookmarkKind.AutoDtcAppeared, "P0171 stored")]
    public void ABookmarkComesBackAsItWasSaved(EventBookmarkKind kind, string? note)
    {
        var encoded = EventBookmarkRecord.Encode(kind, note);

        Assert.That(encoded.FormatId, Is.EqualTo("ovl.event.bookmark.v1"));
        Assert.That(EventBookmarkRecord.TryDecode(encoded.AsSpan(), out EventBookmark? back), Is.True);
        Assert.That(back, Is.EqualTo(new EventBookmark(kind, note)));
        Assert.That(EventBookmarkRecord.Encode(kind, note).AsSpan().ToArray(), Is.EqualTo(encoded.AsSpan().ToArray()));
    }

    [Test]
    public void ANoteLosesControlCharactersAndIsCutAtItsLimit()
    {
        Assert.That(EventBookmarkRecord.CleanNote("  a\r\n\tb\u0007  "), Is.EqualTo("ab"));
        Assert.That(EventBookmarkRecord.CleanNote(" \u0001 "), Is.Null);
        Assert.That(EventBookmarkRecord.CleanNote(new string('x', 500)), Has.Length.EqualTo(EventBookmarkRecord.MaxNoteLength));
        // Never half of a character that needs two.
        string cut = EventBookmarkRecord.CleanNote(new string('x', 79) + "\U0001F697")!;
        Assert.That(cut, Is.EqualTo(new string('x', 79)));
    }

    [Test]
    public void DamagedOrOversizedBytesAreNoBookmark()
    {
        byte[] good = EventBookmarkRecord.Encode(EventBookmarkKind.ManualMark, "note").AsSpan().ToArray();
        byte[][] damaged =
        [
            [],
            [1],
            [1, 0],
            [2, .. good[1..]],
            [1, 99, 0],
            good[..^1],
            [.. good, 0],
            [1, 1, 2, 0xC3, 0x28],
            [1, 1, 3, (byte)'a', 0x0A, (byte)'b'],
            [1, 1, 200, .. Encoding.UTF8.GetBytes(new string('x', 200))],
            new byte[100_000],
        ];

        foreach (byte[] bytes in damaged)
        {
            Assert.That(EventBookmarkRecord.TryDecode(bytes, out _), Is.False, Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, 16))));
        }
    }

    [Test]
    public void AnUnknownKindIsNotSaved() =>
        Assert.That(() => EventBookmarkRecord.Encode((EventBookmarkKind)99), Throws.TypeOf<ArgumentOutOfRangeException>());

    [TestCase("noise from 1HGCM82633A004352 again", "1HGCM82633A004352")]
    [TestCase("device AA:BB:CC:DD:EE:FF", "AA:BB:CC:DD:EE:FF")]
    [TestCase("see C:\\Users\\someone\\notes.txt", "someone")]
    public void SharedTextHidesWhatMayIdentifyAPersonOrCar(string text, string secret) =>
        Assert.That(ShareSafeText.Scrub(text), Does.Not.Contain(secret));

    [TestCase("Repair manual, page 12")]
    [TestCase("https://example.org/manual/12")]
    [TestCase("P0171 stored")]
    public void SharedTextKeepsOrdinaryWords(string text) => Assert.That(ShareSafeText.Scrub(text), Is.EqualTo(text));
}
