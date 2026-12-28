using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace OpenVehicleLab.Core.Export;

/// <summary>
/// The files of one recording's case: the same report, summary and table that are saved as a folder, and its marked
/// moments. Raw evidence, the database, the diary and the car label are never part of it.
/// </summary>
public static class SessionCaseBuilder
{
    public const string BookmarksFileName = "bookmarks.json";

    public static CaseArchive Build(SessionReport session, string sessionId, string appVersion, DateTimeOffset createdUtc)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(appVersion);
        string readings = session.Report.IsPartialAnalysis ? SessionReportFolder.PartialReadingsFileName : SessionReportFolder.ReadingsFileName;
        return new CaseArchive(sessionId, appVersion, createdUtc,
        [
            Text(SessionReportFolder.HtmlFileName, writer => HtmlReportWriter.Write(session, writer)),
            Text(readings, writer => ReadingsCsvWriter.Write(session, writer)),
            Text(SessionReportFolder.SummaryFileName, writer => writer.Write(session.WriteSummary())),
            new CaseEntry(BookmarksFileName, Bookmarks(session)),
        ]);
    }

    // With a byte order mark, as in a report folder, so that Excel shows units correctly after unpacking.
    private static CaseEntry Text(string name, Action<TextWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var writer = new StreamWriter(buffer, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true))
        {
            write(writer);
        }

        return new CaseEntry(name, buffer.ToArray());
    }

    private static byte[] Bookmarks(SessionReport session)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartArray();
            foreach (var mark in session.Report.Bookmarks)
            {
                json.WriteStartObject();
                json.WriteNumber("clockSegmentId", mark.ClockSegmentId);
                json.WriteNumber("timestampTicks", mark.TimestampTicks);
                if (mark.Seconds is { } seconds)
                {
                    json.WriteNumber("seconds", seconds);
                }

                json.WriteString("kind", mark.Kind.ToString());
                WriteWords(json, "tag", mark.Tag);
                if (mark.Note is { } note)
                {
                    WriteWords(json, "note", note);
                }

                json.WriteEndObject();
            }

            json.WriteEndArray();
        }

        return buffer.ToArray();
    }

    // A person's words are written without escapes. The archive refuses any entry with a backslash, which reads as a
    // file path, and the default encoder writes "°", "+" or "<" as one. So a double quote becomes a single quote.
    private static void WriteWords(Utf8JsonWriter json, string name, string words)
    {
        var text = new StringBuilder("\"");
        foreach (Rune rune in ShareSafeText.Scrub(words).EnumerateRunes())
        {
            text.Append(rune.Value switch
            {
                '"' => "'",
                '\\' => "/",
                _ when Rune.IsControl(rune) => " ",
                _ => rune.ToString(),
            });
        }

        json.WritePropertyName(name);
        json.WriteRawValue(text.Append('"').ToString());
    }
}
