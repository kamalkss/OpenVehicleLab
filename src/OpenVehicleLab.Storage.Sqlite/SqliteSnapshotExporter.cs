using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Replay;

namespace OpenVehicleLab.Storage.Sqlite;

/// <summary>
/// Exports a consistent, self-contained SQLite snapshot of a verified terminal session using SQLite's online backup API,
/// then reopens and validates the exported snapshot against the source OVL-CANON-1 evidence digest before atomic publication.
/// </summary>
public static class SqliteSnapshotExporter
{
    public static async Task<SqliteSnapshotExportResult> ExportTerminalSnapshotAsync(
        string workspaceRoot,
        string sessionId,
        string destinationFilePath,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        string sourceDbPath = WorkspacePaths.GetDatabasePath(workspaceRoot, sessionId);
        if (!File.Exists(sourceDbPath))
        {
            throw new FileNotFoundException(
                $"Session database not found for '{sessionId}'.",
                sourceDbPath
            );
        }

        if (string.IsNullOrWhiteSpace(destinationFilePath))
        {
            throw new ArgumentException(
                "Destination file path must not be empty.",
                nameof(destinationFilePath)
            );
        }

        string fullSource = Path.GetFullPath(sourceDbPath);
        string fullDest = Path.GetFullPath(destinationFilePath);
        if (
            string.Equals(
                fullSource,
                fullDest,
                OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal
            )
        )
        {
            throw new IOException("Snapshot destination cannot alias the source session database.");
        }

        if (File.Exists(fullDest) || Directory.Exists(fullDest))
        {
            throw new IOException(
                $"Snapshot destination already exists and will not be overwritten: '{fullDest}'."
            );
        }

        string? destDir = Path.GetDirectoryName(fullDest);
        if (string.IsNullOrEmpty(destDir))
        {
            throw new ArgumentException(
                $"Invalid destination file path '{destinationFilePath}'.",
                nameof(destinationFilePath)
            );
        }

        Directory.CreateDirectory(destDir);
        // Step 1: Validate source is a terminal session and compute its authoritative OVL-CANON-1 digest.
        EvidenceSnapshotHeader sourceHeader;
        string sourceDigest;
        await using (
            SqliteCommittedEvidenceReader sourceReader =
                SqliteCommittedEvidenceReader.OpenTerminalSnapshot(sourceDbPath, sessionId, 256)
        )
        {
            sourceHeader = sourceReader.Header;
            sourceDigest = await CanonicalEvidenceEncoder
                .EncodeAndHashAsync(sourceReader, null, cancellationToken)
                .ConfigureAwait(false);
        }

        // Step 2: Create a consistent SQLite backup into a same-filesystem temp file.
        string tempPath = Path.Combine(destDir, $".ovl-snapshot-{Guid.NewGuid():N}.tmp");
        try
        {
            var srcCsb = new SqliteConnectionStringBuilder
            {
                DataSource = sourceDbPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            };
            var dstCsb = new SqliteConnectionStringBuilder
            {
                DataSource = tempPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
            };
            using (var srcConn = new SqliteConnection(srcCsb.ToString()))
            using (var dstConn = new SqliteConnection(dstCsb.ToString()))
            {
                srcConn.Open();
                dstConn.Open();
                srcConn.BackupDatabase(dstConn);
                using SqliteCommand modeCmd = dstConn.CreateCommand();
                modeCmd.CommandText = "PRAGMA journal_mode = DELETE;";
                modeCmd.ExecuteNonQuery();
            }

            cancellationToken.ThrowIfCancellationRequested();
            // Step 3: Reopen the backup strictly read-only, validate everything, and recompute OVL-CANON-1 digest.
            string backupDigest;
            await using (
                SqliteCommittedEvidenceReader verifyReader =
                    SqliteCommittedEvidenceReader.OpenTerminalSnapshot(tempPath, sessionId, 256)
            )
            {
                if (
                    verifyReader.Header.CommitCursor != sourceHeader.CommitCursor
                    || verifyReader.Header.Completeness != sourceHeader.Completeness
                    || verifyReader.Header.ClockSegments.Length != sourceHeader.ClockSegments.Length
                )
                {
                    throw new InvalidDataException(
                        "Exported SQLite snapshot metadata disagrees with source session."
                    );
                }

                backupDigest = await CanonicalEvidenceEncoder
                    .EncodeAndHashAsync(verifyReader, null, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (!string.Equals(backupDigest, sourceDigest, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Exported SQLite snapshot evidence digest ({backupDigest}) does not match source ({sourceDigest})."
                );
            }

            // Step 4: Compute artifact checksum over the actual exported SQLite file bytes.
            string artifactSha256;
            long byteLength;
            using (
                var fs = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read)
            )
            {
                byteLength = fs.Length;
                byte[] hash = await SHA256
                    .HashDataAsync(fs, cancellationToken)
                    .ConfigureAwait(false);
                artifactSha256 = "sha256:" + Convert.ToHexStringLower(hash);
            }

            // Step 5: Publish atomically on the same filesystem without overwriting.
            File.Move(tempPath, fullDest, overwrite: false);
            return new SqliteSnapshotExportResult(
                fullDest,
                sessionId,
                sourceHeader.CommitCursor,
                sourceHeader.Completeness,
                sourceDigest,
                artifactSha256,
                byteLength
            );
        }
        catch
        {
            TryDeleteFile(tempPath);
            TryDeleteFile(tempPath + "-wal");
            TryDeleteFile(tempPath + "-shm");
            throw;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
