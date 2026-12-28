using System.Collections.Immutable;
using System.IO;
using OpenVehicleLab.Core.Export;

namespace OpenVehicleLab.Desktop.CaseArchive;

/// <summary>What one check of a case archive found, ready to be shown.</summary>
public sealed class CaseArchiveVerificationModel
{
    private readonly CaseVerification _result;

    private CaseArchiveVerificationModel(string fileName, CaseVerification result) => (FileName, _result) = (fileName, result);

    public string FileName { get; }

    public bool IsValid => _result.IsValid;

    public string StatusHeadline => IsValid
        ? "Valid: every file matches the manifest."
        : "NOT valid: do not rely on this archive.";

    public string? ManifestSha256 => _result.ManifestSha256;

    public string? Problem => _result.Problem;

    public ImmutableArray<string> MissingFiles => _result.MissingFiles;

    public ImmutableArray<string> UnexpectedFiles => _result.UnexpectedFiles;

    public ImmutableArray<string> TamperedFiles => _result.TamperedFiles;

    /// <summary>One line for each thing that is wrong. Names come from an untrusted file.</summary>
    public IReadOnlyList<string> Findings =>
    [
        .. Problem is { } problem ? [problem] : Array.Empty<string>(),
        .. MissingFiles.Select(static n => $"Missing: {Printable(n)}"),
        .. UnexpectedFiles.Select(static n => $"Unexpected: {Printable(n)}"),
        .. TamperedFiles.Select(static n => $"Changed: {Printable(n)}"),
    ];

    public static CaseArchiveVerificationModel Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new CaseArchiveVerificationModel(Path.GetFileName(path), CaseArchiveVerifier.Verify(path));
    }

    private static string Printable(string name) => string.Concat(name.Select(static c => char.IsControl(c) ? '?' : c));
}
