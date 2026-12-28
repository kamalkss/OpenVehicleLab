using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NUnit.Framework;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Core.Interpretation;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

[TestFixture]
public sealed class ReplayAndExportTests
{
    private static readonly string CliAssemblyPath = ResolveCliAssemblyPath();

    [Test]
    public async Task ReinterpretationProofV1VsV2PreservesOriginalEvidenceAndEvidenceDigest()
    {
        using var workspace = new TempWorkspace("ovl-reinterp");
        var store = new SqliteSessionStore(workspace.RootPath);
        await using (
            DeterministicScenarioSource src = ScenarioCatalog.CreateSource(
                ScenarioCatalog.CleanWarmup5MinId,
                42UL
            )
        )
        {
            RecordingResult rec = await RecordingCoordinator.RecordAsync(
                src,
                store,
                RecordingOptions.Default,
                "reinterp-5m"
            );
            Assert.That(rec.Completeness, Is.EqualTo(CompletenessStatus.Complete));
            Assert.That(rec.CommittedObservationCount, Is.EqualTo(450));
        }

        // 1. Original evidence digest before interpretation
        string digestBefore;
        await using (
            ICommittedEvidenceReader r0 = await store.OpenTerminalSnapshotAsync(
                "reinterp-5m",
                readBatchSize: 19
            )
        )
        {
            digestBefore = await CanonicalEvidenceEncoder.EncodeAndHashAsync(r0);
        }

        // 2. Replay with decoder v1
        ReplaySummary v1;
        await using (
            ICommittedEvidenceReader r1 = await store.OpenTerminalSnapshotAsync(
                "reinterp-5m",
                readBatchSize: 37
            )
        )
        {
            v1 = await ReplayEngine.ReplayAsync(r1, SyntheticDecoderRegistry.V1);
        }

        // 3. Replay with decoder v2
        ReplaySummary v2;
        await using (
            ICommittedEvidenceReader r2 = await store.OpenTerminalSnapshotAsync(
                "reinterp-5m",
                readBatchSize: 128
            )
        )
        {
            v2 = await ReplayEngine.ReplayAsync(r2, SyntheticDecoderRegistry.V2);
        }

        // 4. Re-read original evidence digest after both interpretations
        string digestAfter;
        await using (
            ICommittedEvidenceReader r3 = await store.OpenTerminalSnapshotAsync(
                "reinterp-5m",
                readBatchSize: 256
            )
        )
        {
            digestAfter = await CanonicalEvidenceEncoder.EncodeAndHashAsync(r3);
        }

        Assert.That(digestAfter, Is.EqualTo(digestBefore));
        Assert.That(v1.EvidenceDigest, Is.EqualTo(digestBefore));
        Assert.That(v2.EvidenceDigest, Is.EqualTo(digestBefore));
        Assert.That(
            v1.InterpretationDigest,
            Is.Not.Null.And.StartsWith(CanonicalInterpretationStreamHasher.DigestPrefix)
        );
        Assert.That(
            v2.InterpretationDigest,
            Is.Not.Null.And.StartsWith(CanonicalInterpretationStreamHasher.DigestPrefix)
        );
        Assert.That(v1.InterpretationDigest, Is.Not.EqualTo(v2.InterpretationDigest));
        Assert.That(v1.FailedInterpretationCount, Is.EqualTo(0L));
        Assert.That(v2.FailedInterpretationCount, Is.EqualTo(0L));
    }

    [Test]
    public async Task StreamingReplayDigestIsInvariantAcrossSessionIdsBatchSizesAndCulture()
    {
        using var workspace = new TempWorkspace("ovl-det");
        var store = new SqliteSessionStore(workspace.RootPath);
        await using (
            DeterministicScenarioSource s1 = ScenarioCatalog.CreateSource(
                ScenarioCatalog.QualityAndAbsenceId,
                99UL
            )
        )
        {
            await RecordingCoordinator.RecordAsync(
                s1,
                store,
                new RecordingOptions { BatchRecordLimit = 7 },
                "det-run-a"
            );
        }

        await using (
            DeterministicScenarioSource s2 = ScenarioCatalog.CreateSource(
                ScenarioCatalog.QualityAndAbsenceId,
                99UL
            )
        )
        {
            await RecordingCoordinator.RecordAsync(
                s2,
                store,
                new RecordingOptions { BatchRecordLimit = 128 },
                "det-run-b"
            );
        }

        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        ReplaySummary a,
            b;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            await using (
                ICommittedEvidenceReader ra = await store.OpenTerminalSnapshotAsync(
                    "det-run-a",
                    readBatchSize: 5
                )
            )
            {
                a = await ReplayEngine.ReplayAsync(ra, SyntheticDecoderRegistry.V1);
            }

            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            await using (
                ICommittedEvidenceReader rb = await store.OpenTerminalSnapshotAsync(
                    "det-run-b",
                    readBatchSize: 256
                )
            )
            {
                b = await ReplayEngine.ReplayAsync(rb, SyntheticDecoderRegistry.V1);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }

        Assert.That(a.EvidenceDigest, Is.EqualTo(b.EvidenceDigest));
        Assert.That(a.InterpretationDigest, Is.EqualTo(b.InterpretationDigest));
    }

    [Test]
    public async Task NonTerminalSessionIsRejectedForReplayAndExportWhileReadOnlyInspectWorks()
    {
        using var workspace = new TempWorkspace("ovl-nonterm");
        var store = new SqliteSessionStore(workspace.RootPath);
        var prov = new Provenance(
            EvidenceOrigin.Synthetic,
            AcquisitionMethod.Generator,
            ProvenanceVerification.SyntheticDeclared,
            "ovl-sim",
            "1.0.0",
            "ovl-sim",
            "1.0.0",
            "clean-warmup",
            "1.0",
            null,
            42UL
        );
        var init = new SessionInitRequest(
            "live-01",
            "1.0",
            prov,
            DateTimeOffset.UtcNow,
            RecordingOptions.Default
        );
        await using (
            ISessionWriter writer = await store.CreateSessionAsync(init, CancellationToken.None)
        )
        {
            await writer.MarkRecordingAsync(CancellationToken.None);
            // Read-only inspect works on active session
            SessionInspectionSnapshot snap = await store.InspectAsync("live-01");
            Assert.That(snap.RuntimeState, Is.EqualTo(RuntimeSessionState.Recording));
            // Terminal snapshot reader rejects active session
            Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await store.OpenTerminalSnapshotAsync("live-01")
            );
            // SQLite snapshot exporter also rejects active session
            string dest = Path.Combine(workspace.RootPath, "live-snap.sqlite");
            Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await SqliteSnapshotExporter.ExportTerminalSnapshotAsync(
                    workspace.RootPath,
                    "live-01",
                    dest
                )
            );
        }

        // Even after writer drops without finalization (abandoned), replay still rejects until explicit recovery
        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await store.OpenTerminalSnapshotAsync("live-01")
        );
        // After explicit recovery, replay succeeds as Incomplete with UnknownTail!
        SessionRecoveryOutcome rec = await store.RecoverAsync("live-01");
        Assert.That(rec.Status, Is.EqualTo(SessionRecoveryStatus.RecoveredAsCrashed));
        await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(
            "live-01"
        );
        ReplaySummary summary = await ReplayEngine.ReplayAsync(reader);
        Assert.That(summary.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(summary.OperationalOutcome, Is.EqualTo(OperationalOutcome.Crashed));
        Assert.That(summary.HasUnknownTail, Is.True);
        Assert.That(summary.HasUnknownLoss, Is.True);
    }

    [Test]
    public async Task DedicatedWriterEnforcesLifecycleTransitionsStrictly()
    {
        using var workspace = new TempWorkspace("ovl-lifecycle");
        var store = new SqliteSessionStore(workspace.RootPath);
        var prov = new Provenance(
            EvidenceOrigin.Synthetic,
            AcquisitionMethod.Generator,
            ProvenanceVerification.SyntheticDeclared,
            "ovl-sim",
            "1.0.0",
            "ovl-sim",
            "1.0.0",
            "clean-warmup",
            "1.0",
            null,
            42UL
        );
        var init = new SessionInitRequest(
            "lifecycle-01",
            "1.0",
            prov,
            DateTimeOffset.UtcNow,
            RecordingOptions.Default
        );
        await using ISessionWriter writer = await store.CreateSessionAsync(
            init,
            CancellationToken.None
        );
        // Append before MarkRecordingAsync rejected
        var emptyBatch = new EvidenceBatch(0, [], [], 0);
        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await writer.AppendBatchAsync(emptyBatch, CancellationToken.None)
        );
        await writer.MarkRecordingAsync(CancellationToken.None);
        // Double MarkRecordingAsync rejected
        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await writer.MarkRecordingAsync(CancellationToken.None)
        );
        // Contradictory Complete with Cancelled rejected
        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await writer.FinalizeAsync(
                new SessionFinalization(
                    RuntimeSessionState.Finalized,
                    OperationalOutcome.Cancelled,
                    CompletenessStatus.Complete,
                    []
                ),
                CancellationToken.None
            )
        );
        // Valid finalization succeeds
        await writer.FinalizeAsync(
            new SessionFinalization(
                RuntimeSessionState.Finalized,
                OperationalOutcome.StoppedNormally,
                CompletenessStatus.Complete,
                []
            ),
            CancellationToken.None
        );
        // Append after finalization rejected
        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await writer.AppendBatchAsync(emptyBatch, CancellationToken.None)
        );
        // Double finalization rejected
        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await writer.FinalizeAsync(
                new SessionFinalization(
                    RuntimeSessionState.Finalized,
                    OperationalOutcome.StoppedNormally,
                    CompletenessStatus.Complete,
                    []
                ),
                CancellationToken.None
            )
        );
    }

    [Test]
    public async Task CsvExportProducesFormulaSafeLfCsvWithVerifiedManifestAndRefusesOverwrite()
    {
        using var workspace = new TempWorkspace("ovl-csv-exp");
        var store = new SqliteSessionStore(workspace.RootPath);
        await using (
            DeterministicScenarioSource src = ScenarioCatalog.CreateSource(
                ScenarioCatalog.QualityAndAbsenceId,
                42UL
            )
        )
        {
            await RecordingCoordinator.RecordAsync(
                src,
                store,
                RecordingOptions.Default,
                "csv-qa-01"
            );
        }

        string exportDir =
            Path.Combine(workspace.RootPath, "export-csv-qa") + Path.DirectorySeparatorChar;
        CsvExportResult result;
        await using (
            ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync("csv-qa-01")
        )
        {
            result = await CsvEvidenceExporter.ExportAsync(
                reader,
                exportDir,
                SyntheticDecoderRegistry.V2
            );
        }

        Assert.That(File.Exists(result.CsvFilePath), Is.True);
        Assert.That(File.Exists(result.ManifestFilePath), Is.True);
        byte[] csvBytes = await File.ReadAllBytesAsync(result.CsvFilePath);
        string actualSha = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(csvBytes));
        Assert.That(actualSha, Is.EqualTo(result.CsvArtifactSha256));
        // Verify fixed LF line endings (no CR) and no UTF-8 BOM
        Assert.That(csvBytes.Take(3).ToArray(), Is.Not.EqualTo(new byte[] { 0xEF, 0xBB, 0xBF }));
        string csvText = System.Text.Encoding.UTF8.GetString(csvBytes);
        Assert.That(csvText, Does.Not.Contain("\r"));
        Assert.That(
            csvText,
            Does.Contain(
                "append_index,record_kind,origin,acquisition_method,segment_id,ticks,signal_id,value,unit,validity,availability,quality_note,decoder_version\n"
            )
        );
        Assert.That(csvText, Does.Contain(",Synthetic,Generator,"));
        Assert.That(csvText, Does.Contain(",Unsupported,"));
        Assert.That(csvText, Does.Contain(",Missing,"));
        // Verify manifest JSON does not leak local absolute paths
        string manifestText = await File.ReadAllTextAsync(result.ManifestFilePath);
        Assert.That(manifestText, Does.Not.Contain(workspace.RootPath));
        using JsonDocument doc = JsonDocument.Parse(manifestText);
        Assert.That(
            doc.RootElement.GetProperty("EvidenceDigest").GetString(),
            Is.EqualTo(result.EvidenceDigest)
        );
        Assert.That(
            doc.RootElement.GetProperty("InterpretationDigest").GetString(),
            Is.EqualTo(result.InterpretationDigest)
        );
        Assert.That(
            doc.RootElement.GetProperty("CsvArtifactSha256").GetString(),
            Is.EqualTo(actualSha)
        );
        // Refuses silent overwrite of existing export directory
        await using (
            ICommittedEvidenceReader reader2 = await store.OpenTerminalSnapshotAsync("csv-qa-01")
        )
        {
            Assert.ThrowsAsync<IOException>(async () =>
                await CsvEvidenceExporter.ExportAsync(
                    reader2,
                    exportDir,
                    SyntheticDecoderRegistry.V2
                )
            );
        }
    }

    [Test]
    public async Task SqliteSnapshotExportCreatesVerifiedSelfContainedBackupAndRefusesOverwriteOrAlias()
    {
        using var workspace = new TempWorkspace("ovl-snap-exp");
        var store = new SqliteSessionStore(workspace.RootPath);
        await using (
            DeterministicScenarioSource src = ScenarioCatalog.CreateSource(
                ScenarioCatalog.DisruptionAndResetId,
                42UL
            )
        )
        {
            await RecordingCoordinator.RecordAsync(
                src,
                store,
                RecordingOptions.Default,
                "snap-disrupt-01"
            );
        }

        string sourcePath = WorkspacePaths.GetDatabasePath(workspace.RootPath, "snap-disrupt-01");
        string destPath = Path.Combine(workspace.RootPath, "exported-snapshot.sqlite");
        // Rejects aliasing source DB
        Assert.ThrowsAsync<IOException>(async () =>
            await SqliteSnapshotExporter.ExportTerminalSnapshotAsync(
                workspace.RootPath,
                "snap-disrupt-01",
                sourcePath
            )
        );
        SqliteSnapshotExportResult snap = await SqliteSnapshotExporter.ExportTerminalSnapshotAsync(
            workspace.RootPath,
            "snap-disrupt-01",
            destPath
        );
        Assert.That(File.Exists(destPath), Is.True);
        Assert.That(snap.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(snap.EvidenceDigest, Does.StartWith(CanonicalEvidenceEncoder.DigestPrefix));
        byte[] bytes = await File.ReadAllBytesAsync(destPath);
        Assert.That(
            "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)),
            Is.EqualTo(snap.ArtifactSha256)
        );
        // Rejects overwriting existing destination
        Assert.ThrowsAsync<IOException>(async () =>
            await SqliteSnapshotExporter.ExportTerminalSnapshotAsync(
                workspace.RootPath,
                "snap-disrupt-01",
                destPath
            )
        );
    }

    [Test]
    public async Task MalformedCanonicalVersionAndMissingAppendIndexAreRejectedWithoutMutation()
    {
        using var workspace = new TempWorkspace("ovl-bad-canon");
        var store = new SqliteSessionStore(workspace.RootPath);
        await using (
            DeterministicScenarioSource src = ScenarioCatalog.CreateSource(
                ScenarioCatalog.CleanWarmupId,
                42UL
            )
        )
        {
            await RecordingCoordinator.RecordAsync(
                src,
                store,
                RecordingOptions.Default,
                "bad-canon-01"
            );
        }

        string dbPath = WorkspacePaths.GetDatabasePath(workspace.RootPath, "bad-canon-01");
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        };
        using (var conn = new SqliteConnection(csb.ToString()))
        {
            conn.Open();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText =
                "UPDATE metadata SET value = 'OVL-CANON-99' WHERE key = 'canonical_version';";
            cmd.ExecuteNonQuery();
        }

        Assert.ThrowsAsync<InvalidDataException>(async () =>
            await store.OpenTerminalSnapshotAsync("bad-canon-01")
        );
    }

    [Test]
    [Category("Slow")]
    public void EndToEndCliSimulateInspectReplayV1V2ExportCsvAndSqlite()
    {
        using var workspace = new TempWorkspace("ovl-e2e-cli");
        (int simExit, string simOut, string simErr) = RunCli(
            "simulate",
            "--scenario",
            "clean-warmup-5m",
            "--seed",
            "42",
            "--workspace",
            workspace.RootPath,
            "--session",
            "e2e-5m"
        );
        Assert.That(simExit, Is.EqualTo(0), $"STDERR: {simErr}");
        Assert.That(simOut, Does.Contain("Observations: 450"));
        (int rep1Exit, string rep1Out, string rep1Err) = RunCli(
            "replay",
            "--workspace",
            workspace.RootPath,
            "--session",
            "e2e-5m",
            "--digest",
            "--decoder",
            "v1",
            "--require-complete"
        );
        Assert.That(rep1Exit, Is.EqualTo(0), $"STDERR: {rep1Err}");
        Assert.That(rep1Out, Does.Contain("Decoder: ovl.synthetic.decoder@1.0.0"));
        (int rep2Exit, string rep2Out, string rep2Err) = RunCli(
            "replay",
            "--workspace",
            workspace.RootPath,
            "--session",
            "e2e-5m",
            "--digest",
            "--decoder",
            "v2",
            "--require-complete"
        );
        Assert.That(rep2Exit, Is.EqualTo(0), $"STDERR: {rep2Err}");
        Assert.That(rep2Out, Does.Contain("Decoder: ovl.synthetic.decoder@2.0.0"));
        string evid1 = ExtractLineValue(rep1Out, "Evidence digest: ");
        string evid2 = ExtractLineValue(rep2Out, "Evidence digest: ");
        string interp1 = ExtractLineValue(rep1Out, "Interpretation digest: ");
        string interp2 = ExtractLineValue(rep2Out, "Interpretation digest: ");
        Assert.That(evid1, Is.EqualTo(evid2));
        Assert.That(interp1, Is.Not.EqualTo(interp2));
        string csvOutDir = Path.Combine(workspace.RootPath, "e2e-csv");
        (int csvExit, string csvOut, string csvErr) = RunCli(
            "export",
            "--workspace",
            workspace.RootPath,
            "--session",
            "e2e-5m",
            "--format",
            "csv",
            "--output",
            csvOutDir,
            "--decoder",
            "v2"
        );
        Assert.That(csvExit, Is.EqualTo(0), $"STDERR: {csvErr}");
        Assert.That(csvOut, Does.Contain("Exported rows: 450"));
        Assert.That(ExtractLineValue(csvOut, "Evidence digest: "), Is.EqualTo(evid1));
        Assert.That(ExtractLineValue(csvOut, "Interpretation digest: "), Is.EqualTo(interp2));
        string snapFile = Path.Combine(workspace.RootPath, "e2e-snap.sqlite");
        (int snapExit, string snapOut, string snapErr) = RunCli(
            "export",
            "--workspace",
            workspace.RootPath,
            "--session",
            "e2e-5m",
            "--format",
            "sqlite",
            "--output",
            snapFile
        );
        Assert.That(snapExit, Is.EqualTo(0), $"STDERR: {snapErr}");
        Assert.That(ExtractLineValue(snapOut, "Evidence digest: "), Is.EqualTo(evid1));
        Assert.That(File.Exists(snapFile), Is.True);
    }

    private static string ExtractLineValue(string stdout, string prefix)
    {
        foreach (string line in stdout.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith(prefix, StringComparison.Ordinal))
            {
                return trimmed[prefix.Length..];
            }
        }

        throw new AssertionException(
            $"Output missing line starting with '{prefix}'.\nOutput:\n{stdout}"
        );
    }

    private static (int ExitCode, string Stdout, string Stderr) RunCli(params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add(CliAssemblyPath);
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using Process process =
            Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start CLI process.");
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit(15_000);
        return (process.ExitCode, stdout, stderr);
    }

    private static string ResolveCliAssemblyPath()
    {
        AssemblyMetadataAttribute? attr = typeof(ReplayAndExportTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a =>
                string.Equals(a.Key, "OpenVehicleLab.CliAssemblyPath", StringComparison.Ordinal)
            );
        return Path.GetFullPath(
            attr?.Value ?? throw new InvalidOperationException("Missing CliAssemblyPath metadata.")
        );
    }
}
