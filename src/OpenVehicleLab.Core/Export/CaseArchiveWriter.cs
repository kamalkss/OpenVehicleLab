using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Export;

/// <summary>One file of a case, as bytes of UTF-8 text.</summary>
public sealed record CaseEntry(string Path, ReadOnlyMemory<byte> Content);

public sealed record CaseArchive(string SessionId, string AppVersion, DateTimeOffset CreatedUtc, ImmutableArray<CaseEntry> Files);

/// <summary>
/// Writes <c>ovl.case-archive.v1</c>: a zip with the files of one case and a manifest of their SHA-256 sums. The same
/// input gives the same bytes. Nothing is written when any entry is not safe to share.
/// <para>
/// The sums show that a file was changed after the archive was made. There is no signature: someone who rewrites the
/// manifest as well is not detected, unless the manifest's own sum was kept elsewhere.
/// </para>
/// </summary>
public static class CaseArchiveWriter
{
    public const string FormatVersion = "ovl.case-archive.v1";
    public const string ManifestName = "manifest.json";

    private static readonly ImmutableHashSet<string> ApprovedNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        SessionReportFolder.HtmlFileName, SessionReportFolder.SummaryFileName, SessionReportFolder.ReadingsFileName,
        SessionReportFolder.PartialReadingsFileName, SessionReportFolder.AdapterFileName, SessionReportFolder.DiaryFileName,
        "bookmarks.json", "metadata.json");

    /// <returns>The SHA-256 of the manifest, to keep apart from the archive.</returns>
    /// <exception cref="InvalidOperationException">An entry may not be archived. The message names it, never its content.</exception>
    public static string Write(Stream output, CaseArchive archive)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(archive);
        CaseEntry[] files = [.. archive.Files.OrderBy(static f => f.Path, StringComparer.Ordinal)];
        Require(IsShareSafe(archive.SessionId) && IsShareSafe(archive.AppVersion), "The session ID or app version is not safe to share.");
        Require(files.Length is > 0 and <= CaseArchiveVerifier.MaxFiles, "A case needs 1 to 100 files.");
        Require(files.Sum(static f => (long)f.Content.Length) <= CaseArchiveVerifier.MaxTotalBytes, "The case is larger than 64 MiB.");
        Require(archive.CreatedUtc.UtcDateTime.Year is >= 1980 and <= 2107, "A zip file cannot hold that date.");
        for (int i = 0; i < files.Length; i++)
        {
            string path = files[i].Path;
            Require(ApprovedNames.Contains(path), "A file name is not one of the approved case files.");
            Require(i == 0 || path != files[i - 1].Path, $"'{path}' is given twice.");
            Require(IsShareSafeText(files[i].Content.Span), $"'{path}' is not text, or holds a path, a device address or a vehicle number.");
        }

        byte[] manifest = Manifest(archive, files);
        var created = new DateTimeOffset(archive.CreatedUtc.UtcDateTime, TimeSpan.Zero);
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, ManifestName, manifest, created);
            foreach (CaseEntry file in files)
            {
                Add(zip, file.Path, file.Content.Span, created);
            }
        }

        return Sha256(manifest);
    }

    internal static string Sha256(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void Require(bool holds, string problem)
    {
        if (!holds)
        {
            throw new InvalidOperationException(problem);
        }
    }

    private static void Add(ZipArchive zip, string name, ReadOnlySpan<byte> content, DateTimeOffset created)
    {
        ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = created;
        using Stream stream = entry.Open();
        stream.Write(content);
    }

    private static byte[] Manifest(CaseArchive archive, CaseEntry[] files)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("formatVersion", FormatVersion);
            json.WriteString("createdUtc", archive.CreatedUtc.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            json.WriteString("appVersion", archive.AppVersion);
            json.WriteString("sessionId", archive.SessionId);
            json.WriteBoolean("shareSafe", true);
            json.WriteStartArray("files");
            foreach (CaseEntry file in files)
            {
                json.WriteStartObject();
                json.WriteString("path", file.Path);
                json.WriteNumber("sizeBytes", file.Content.Length);
                json.WriteString("sha256", Sha256(file.Content.Span));
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return buffer.ToArray();
    }

    private static bool IsShareSafeText(ReadOnlySpan<byte> bytes)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        return IsShareSafe(text.TrimStart('\uFEFF'));
    }

    private static bool IsShareSafe(string text)
    {
        if (text.Contains('\0'))
        {
            return false;
        }

        foreach (string word in WithoutMarkupSlashes(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (ShareSafeText.Scrub(word) != word)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The "/" of a closing or empty tag, such as &lt;/h2&gt; or &lt;br/&gt;, would read as the start of a path.</summary>
    private static string WithoutMarkupSlashes(string text)
    {
        var result = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '<' && i + 1 < text.Length && text[i + 1] == '/' && ClosingTagEnd(text, i + 2) is int end and > 0)
            {
                result.Append(' ');
                i = end;
            }
            else if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '>')
            {
                result.Append(' ');
            }
            else
            {
                result.Append(text[i]);
            }
        }

        return result.ToString();
    }

    private static int ClosingTagEnd(string text, int start)
    {
        int end = start;
        while (end < text.Length && char.IsAsciiLetterOrDigit(text[end]))
        {
            end++;
        }

        return end > start && end - start <= 16 && end < text.Length && text[end] == '>' ? end : -1;
    }
}
