using System.IO.Compression;
using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Export;

namespace OpenVehicleLab.Core.Tests.Export;

[TestFixture]
public sealed class SessionCaseBuilderTests
{
    // A backslash anywhere in an entry reads as a file path, so none of these may be written as an escape.
    [TestCase("coolant 90 °C", "coolant 90 °C")]
    [TestCase("idle 700+ rpm <fan> & it's on", "idle 700+ rpm <fan> & it's on")]
    [TestCase("said \"rattle\" here", "said 'rattle' here")]
    public void ABookmarkNoteWithSignsOrLettersOutsideAsciiStillExports(string note, string expected)
    {
        var report = OfflineDiagnosticInvestigator.Investigate(null, null, null) with
        {
            Bookmarks = [new SessionEventBookmark(1, 1, 10, null, default, "mark", note)],
        };
        CaseArchive archive = SessionCaseBuilder.Build(
            new SessionReport(report, new Dictionary<byte, bool>(), "synthetic", "Complete"), "session-1", "1.0.0", new DateTimeOffset(2026, 12, 27, 10, 0, 0, TimeSpan.Zero));
        using var output = new MemoryStream();

        CaseArchiveWriter.Write(output, archive);

        using var zip = new ZipArchive(new MemoryStream(output.ToArray()), ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.GetEntry(SessionCaseBuilder.BookmarksFileName)!.Open());
        using var json = JsonDocument.Parse(reader.ReadToEnd());
        Assert.That(json.RootElement[0].GetProperty("note").GetString(), Is.EqualTo(expected));
    }
}
