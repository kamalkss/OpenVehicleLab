namespace OpenVehicleLab.Desktop.CaseArchive;

/// <param name="ManifestSha256">To keep apart from the archive: the archive is not signed.</param>
public sealed record CaseArchiveExportResult(string Path, string ManifestSha256);
