using System.Collections.Immutable;
using System.IO.Compression;
using System.Text.Json;

namespace OpenVehicleLab.Core.Export;

/// <param name="Problem">Why the archive could not be checked at all, or null when the files were compared.</param>
/// <param name="ManifestSha256">The sum of the manifest, to compare with one kept apart from the archive.</param>
public sealed record CaseVerification(
    string? Problem,
    ImmutableArray<string> MissingFiles,
    ImmutableArray<string> UnexpectedFiles,
    ImmutableArray<string> TamperedFiles,
    string? ManifestSha256 = null)
{
    public bool IsValid => Problem is null && MissingFiles.IsEmpty && UnexpectedFiles.IsEmpty && TamperedFiles.IsEmpty;
}

/// <summary>Checks a case archive against its manifest. The file is untrusted: it is bounded and nothing is unpacked to disk.</summary>
public static class CaseArchiveVerifier
{
    public const int MaxFiles = 100;
    public const long MaxTotalBytes = 64L * 1024 * 1024;
    private const long MaxArchiveBytes = 128L * 1024 * 1024;
    private const int MaxManifestBytes = 1024 * 1024;

    public static CaseVerification Verify(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            using FileStream file = File.OpenRead(path);
            return Verify(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return Refused("The file could not be opened.");
        }
    }

    /// <param name="archive">A seekable stream. The caller keeps ownership.</param>
    public static CaseVerification Verify(Stream archive)
    {
        ArgumentNullException.ThrowIfNull(archive);
        if (!archive.CanSeek || archive.Length > MaxArchiveBytes)
        {
            return Refused("The archive is too large to check.");
        }

        try
        {
            using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
            return Check(zip);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
        {
            return Refused("The file is not a readable zip archive.");
        }
    }

    private static CaseVerification Check(ZipArchive zip)
    {
        if (zip.Entries.Count > MaxFiles + 1)
        {
            return Refused($"The archive has more than {MaxFiles} files.");
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long total = 0;
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            string name = entry.FullName;
            if (name.Length == 0 || name[0] == '/' || name.Contains('\\') || name.Contains(':') || name.Split('/').Contains(".."))
            {
                return Refused("An entry has a path that is not allowed.");
            }

            if (!names.Add(name))
            {
                return Refused("Two entries have the same name.");
            }

            // The declared size can lie, so the bytes are counted while they are unpacked.
            if (ReadAtMost(entry, MaxTotalBytes - total) is not { } content)
            {
                return Refused("The unpacked files are larger than 64 MiB.");
            }

            total += content.Length;
            contents.Add(name, content);
        }

        if (!contents.Remove(CaseArchiveWriter.ManifestName, out byte[]? manifest) || manifest.Length > MaxManifestBytes)
        {
            return Refused("The archive has no manifest.json of a usable size.");
        }

        if (ReadManifest(manifest) is not { } listed)
        {
            return Refused("manifest.json is not a valid ovl.case-archive.v1 manifest.");
        }

        return new CaseVerification(
            null,
            [.. listed.Keys.Where(n => !contents.ContainsKey(n)).Order(StringComparer.Ordinal)],
            [.. contents.Keys.Where(n => !listed.ContainsKey(n)).Order(StringComparer.Ordinal)],
            [.. contents.Where(c => listed.TryGetValue(c.Key, out var expected)
                    && (expected.Size != c.Value.Length || expected.Sha256 != CaseArchiveWriter.Sha256(c.Value)))
                .Select(static c => c.Key).Order(StringComparer.Ordinal)],
            CaseArchiveWriter.Sha256(manifest));
    }

    private static byte[]? ReadAtMost(ZipArchiveEntry entry, long limit)
    {
        using Stream stream = entry.Open();
        using var into = new MemoryStream();
        byte[] block = new byte[81_920];
        int read;
        while ((read = stream.Read(block, 0, block.Length)) > 0)
        {
            if (into.Length + read > limit)
            {
                return null;
            }

            into.Write(block, 0, read);
        }

        return into.ToArray();
    }

    private static Dictionary<string, (long Size, string Sha256)>? ReadManifest(byte[] manifest)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(manifest, new JsonDocumentOptions { MaxDepth = 8 });
            JsonElement root = document.RootElement;
            if (root.GetProperty("formatVersion").GetString() != CaseArchiveWriter.FormatVersion
                || !root.GetProperty("shareSafe").GetBoolean())
            {
                return null;
            }

            var files = new Dictionary<string, (long, string)>(StringComparer.Ordinal);
            foreach (JsonElement file in root.GetProperty("files").EnumerateArray())
            {
                if (file.GetProperty("path").GetString() is not { } path
                    || file.GetProperty("sha256").GetString() is not { } sum
                    || !files.TryAdd(path, (file.GetProperty("sizeBytes").GetInt64(), sum)))
                {
                    return null;
                }
            }

            return files;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static CaseVerification Refused(string problem) => new(problem, [], [], []);
}
