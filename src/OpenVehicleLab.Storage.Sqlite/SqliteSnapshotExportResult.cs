using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Replay;

namespace OpenVehicleLab.Storage.Sqlite;

public sealed record SqliteSnapshotExportResult(
    string DestinationPath,
    string SessionId,
    long CommitCursor,
    CompletenessStatus Completeness,
    string EvidenceDigest,
    string ArtifactSha256,
    long ArtifactByteLength
);
