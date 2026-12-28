using System.Collections.Immutable;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Export;

/// <param name="RemoteRequestsLeftOut">The CSV format would show a remote request as an ordinary data frame.</param>
/// <param name="ErrorFramesLeftOut">The CSV format has no error frames.</param>
/// <param name="UnreadableRecords">Raw CAN records that could not be read. They stay in the session.</param>
/// <param name="GapRecordCount">Recorded losses, listed in the manifest because the CSV format cannot hold them.</param>
public sealed record SavvyCanExportResult(
    string OutputDirectory,
    ImmutableArray<SavvyCanExportFile> Files,
    string ManifestFilePath,
    long FrameCount,
    long RemoteRequestsLeftOut,
    long ErrorFramesLeftOut,
    long UnreadableRecords,
    long GapRecordCount,
    long KnownLostCount,
    string EvidenceDigest,
    string Origin,
    CompletenessStatus Completeness);
