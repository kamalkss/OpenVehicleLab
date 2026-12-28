using System.Diagnostics;
using System.Globalization;
using System.IO.MemoryMappedFiles;
using NUnit.Framework;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

[TestFixture]
public sealed class CrashRecoveryAndOwnershipTests
{
    private const string ChildModeEnv = "OVL_CRASH_CHILD_MODE";
    private const string ChildWorkspaceEnv = "OVL_CRASH_CHILD_WORKSPACE";
    private const string ChildSessionEnv = "OVL_CRASH_CHILD_SESSION";
    private const string ChildReadyFileEnv = "OVL_CRASH_CHILD_READY_FILE";

    private static Provenance CreateTestProvenance(
        string scenarioId = "crash-boundary-child",
        ulong seed = 777UL
    ) =>
        new(
            EvidenceOrigin.Synthetic,
            AcquisitionMethod.Generator,
            ProvenanceVerification.SyntheticDeclared,
            "ovl-sim",
            "1.0.0",
            "ovl-sim",
            "1.0.0",
            scenarioId,
            "1.0",
            null,
            seed
        );

    /// <summary>
    /// Helper entry point executed ONLY when spawned as a real child OS process by crash/exclusivity tests.
    /// Does nothing during normal test runs.
    /// </summary>
    [Test]
    public async Task CrashChildProcessWorkerEntryPoint()
    {
        string? mode = Environment.GetEnvironmentVariable(ChildModeEnv);
        if (string.IsNullOrEmpty(mode))
        {
            return;
        }

        string workspace =
            Environment.GetEnvironmentVariable(ChildWorkspaceEnv)
            ?? throw new InvalidOperationException("Missing workspace env var.");
        string sessionId =
            Environment.GetEnvironmentVariable(ChildSessionEnv)
            ?? throw new InvalidOperationException("Missing session env var.");
        string readyFile =
            Environment.GetEnvironmentVariable(ChildReadyFileEnv)
            ?? throw new InvalidOperationException("Missing ready file env var.");
        var store = new SqliteSessionStore(workspace);
        var init = new SessionInitRequest(
            sessionId,
            "1.0",
            CreateTestProvenance(),
            DateTimeOffset.UtcNow,
            RecordingOptions.Default
        );
        // Intentionally do NOT dispose cleanly if killed by parent.
        ISessionWriter writer = await store.CreateSessionAsync(init, CancellationToken.None);
        await writer.MarkRecordingAsync(CancellationToken.None);
        var seg = new RegisteredClockSegment(
            new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000),
            StartedAtAppend: 0
        );
        byte[] payload = [0xDE, 0xAD, 0xBE, 0xEF];
        var records = new List<AssembledRecord>(capacity: 5);
        for (int i = 1; i <= 5; i++)
        {
            records.Add(
                new AssembledRecord(
                    i,
                    RecordKind.RawBytes,
                    new ClockTimestamp(seg.Segment.SegmentId, i * 100),
                    "sim/crash/channel",
                    i,
                    Sample: null,
                    RawPayload: OwnedBytes.CopyFrom("raw-v1", payload),
                    Quality: null
                )
            );
        }

        await writer.AppendBatchAsync(
            new EvidenceBatch(0, [seg], records, 256),
            CancellationToken.None
        );
        // Signal parent atomically that 5 records are durably committed and writer lock is still held.
        string tmpReady = readyFile + ".tmp";
        await File.WriteAllTextAsync(tmpReady, $"COMMITTED_5 {Environment.ProcessId}");
        File.Move(tmpReady, readyFile, overwrite: true);
        // Hold lock and keep process alive until parent kills us (or 30s safety timeout).
        await Task.Delay(TimeSpan.FromSeconds(30));
    }

    [Test]
    [Category("Slow")]
    public async Task KilledChildProcessPreservesCommittedPrefixAndRecoversAsCrashed()
    {
        using var workspace = new TempWorkspace("ovl-child-kill");
        string sessionId = "crash-kill-01";
        string readyFile = Path.Combine(workspace.RootPath, "ready.txt");
        using Process child = SpawnCrashChild(
            "hold-after-commit",
            workspace.RootPath,
            sessionId,
            readyFile
        );
        try
        {
            await WaitForReadyFileAsync(readyFile, child, TimeSpan.FromSeconds(25));
            // While child is still alive, recovery MUST detect active writer and refuse to mutate.
            var store = new SqliteSessionStore(workspace.RootPath);
            SessionRecoveryOutcome whileAlive = await store.RecoverAsync(sessionId);
            Assert.That(whileAlive.Status, Is.EqualTo(SessionRecoveryStatus.ActiveWriterDetected));
            // Strictly read-only inspection works even while writer is active (WAL mode).
            SessionInspectionSnapshot beforeKill = await store.InspectAsync(sessionId);
            Assert.That(beforeKill.CommitCursor, Is.EqualTo(5L));
            Assert.That(beforeKill.RuntimeState, Is.EqualTo(RuntimeSessionState.Recording));
            Assert.That(beforeKill.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
            // `dotnet test` only launches: the writer lives in a testhost below it, which can outlast the launcher.
            string ready = await File.ReadAllTextAsync(readyFile);
            using Process writerProcess = Process.GetProcessById(int.Parse(ready.Split(' ')[1], CultureInfo.InvariantCulture));
            // Abruptly terminate the child process (simulating process crash).
            child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync();
            await writerProcess.WaitForExitAsync();
            // Allow OS kernel handle release for terminated child process tree (e.g. testhost grandchild on Windows).
            SessionRecoveryOutcome afterKill = await store.RecoverAsync(sessionId);
            Stopwatch releaseSw = Stopwatch.StartNew();
            while (
                afterKill.Status == SessionRecoveryStatus.ActiveWriterDetected
                && releaseSw.Elapsed < TimeSpan.FromSeconds(5)
            )
            {
                await Task.Delay(50);
                afterKill = await store.RecoverAsync(sessionId);
            }

            Assert.That(afterKill.Status, Is.EqualTo(SessionRecoveryStatus.RecoveredAsCrashed));
            Assert.That(afterKill.CommittedCursor, Is.EqualTo(5L));
            SessionInspectionSnapshot afterRecovery = await store.InspectAsync(sessionId);
            Assert.That(afterRecovery.RuntimeState, Is.EqualTo(RuntimeSessionState.Faulted));
            Assert.That(afterRecovery.OperationalOutcome, Is.EqualTo(OperationalOutcome.Crashed));
            Assert.That(afterRecovery.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
            Assert.That(afterRecovery.CommitCursor, Is.EqualTo(5L));
            Assert.That(afterRecovery.ObservationCount, Is.EqualTo(5));
            Assert.That(afterRecovery.CompletenessReasons, Does.Contain("UncleanShutdown"));
            Assert.That(afterRecovery.CompletenessReasons, Does.Contain("UnknownTail"));
            // Second recovery call is idempotent (leaves recovered Crashed/Incomplete session unchanged).
            SessionRecoveryOutcome secondRecovery = await store.RecoverAsync(sessionId);
            Assert.That(
                secondRecovery.Status,
                Is.EqualTo(SessionRecoveryStatus.RecoveredAsCrashed)
            );
            Assert.That(secondRecovery.Detail, Does.Contain("already recovered").IgnoreCase);
            Assert.That(secondRecovery.CommittedCursor, Is.EqualTo(5L));
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                child.WaitForExit(5000);
            }
        }
    }

    /// <summary>
    /// A process that is still being torn down can have let go of the session lock while the shared memory of its
    /// database is still mapped. On Windows SQLite then cannot reset that file (SQLITE_IOERR_TRUNCATE).
    /// </summary>
    [Test]
    public async Task RecoveryWaitsForADyingProcessToLetGoOfTheSharedMemory()
    {
        using var workspace = new TempWorkspace("ovl-shm-held");
        var store = new SqliteSessionStore(workspace.RootPath);
        var init = new SessionInitRequest("shm-held-01", "1.0", CreateTestProvenance(), DateTimeOffset.UtcNow, RecordingOptions.Default);
        await using (ISessionWriter writer = await store.CreateSessionAsync(init, CancellationToken.None))
        {
            await writer.MarkRecordingAsync(CancellationToken.None);
        }

        string shm = WorkspacePaths.GetDatabasePath(workspace.RootPath, "shm-held-01") + "-shm";
        await File.WriteAllBytesAsync(shm, new byte[32_768]);
        var file = new FileStream(shm, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        MemoryMappedFile map = MemoryMappedFile.CreateFromFile(file, null, 0, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false);
        Task release = Task.Run(async () =>
        {
            await Task.Delay(300);
            map.Dispose();
        });

        SessionRecoveryOutcome outcome = await store.RecoverAsync("shm-held-01");
        await release;

        Assert.That(outcome.Status, Is.EqualTo(SessionRecoveryStatus.RecoveredAsCrashed), outcome.Detail);
    }

    [Test]
    public async Task SameSessionCannotBeOpenedByTwoWritersSimultaneously()
    {
        using var workspace = new TempWorkspace("ovl-lock-excl");
        var store = new SqliteSessionStore(workspace.RootPath);
        var init = new SessionInitRequest(
            "exclusive-01",
            "1.0",
            CreateTestProvenance("clean-warmup", 42UL),
            DateTimeOffset.UtcNow,
            RecordingOptions.Default
        );
        await using ISessionWriter first = await store.CreateSessionAsync(
            init,
            CancellationToken.None
        );
        Assert.ThrowsAsync<IOException>(async () =>
            await store.CreateSessionAsync(init, CancellationToken.None)
        );
    }

    [Test]
    public async Task ReadOnlyInspectNeverMutatesUncleanSession()
    {
        using var workspace = new TempWorkspace("ovl-readonly-inspect");
        var store = new SqliteSessionStore(workspace.RootPath);
        var init = new SessionInitRequest(
            "unclean-ro-01",
            "1.0",
            CreateTestProvenance("clean-warmup", 42UL),
            DateTimeOffset.UtcNow,
            RecordingOptions.Default
        );
        await using (
            ISessionWriter writer = await store.CreateSessionAsync(init, CancellationToken.None)
        )
        {
            await writer.MarkRecordingAsync(CancellationToken.None);
        }

        SessionInspectionSnapshot first = await store.InspectAsync("unclean-ro-01");
        SessionInspectionSnapshot second = await store.InspectAsync("unclean-ro-01");
        Assert.That(first.RuntimeState, Is.EqualTo(RuntimeSessionState.Recording));
        Assert.That(first.OperationalOutcome, Is.Null);
        Assert.That(first.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(second.RuntimeState, Is.EqualTo(RuntimeSessionState.Recording));
        Assert.That(second.OperationalOutcome, Is.Null);
    }

    [Test]
    public async Task RecoveryLeavesFinalizedCompleteSessionUntouched()
    {
        using var workspace = new TempWorkspace("ovl-finalized-recovery");
        var store = new SqliteSessionStore(workspace.RootPath);
        await using DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmupId,
            42UL
        );
        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source,
            store,
            RecordingOptions.Default,
            "finalized-01"
        );
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        SessionRecoveryOutcome outcome = await store.RecoverAsync("finalized-01");
        Assert.That(outcome.Status, Is.EqualTo(SessionRecoveryStatus.AlreadyFinalized));
        Assert.That(outcome.CommittedCursor, Is.EqualTo(result.CommittedCursor));
        SessionInspectionSnapshot snapshot = await store.InspectAsync("finalized-01");
        Assert.That(snapshot.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(snapshot.RuntimeState, Is.EqualTo(RuntimeSessionState.Finalized));
    }

    private static Process SpawnCrashChild(
        string mode,
        string workspacePath,
        string sessionId,
        string readyFile
    )
    {
        string testAssemblyPath = typeof(CrashRecoveryAndOwnershipTests).Assembly.Location;
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("test");
        psi.ArgumentList.Add(testAssemblyPath);
        psi.ArgumentList.Add("--filter");
        psi.ArgumentList.Add("FullyQualifiedName~CrashChildProcessWorkerEntryPoint");
        psi.Environment[ChildModeEnv] = mode;
        psi.Environment[ChildWorkspaceEnv] = workspacePath;
        psi.Environment[ChildSessionEnv] = sessionId;
        psi.Environment[ChildReadyFileEnv] = readyFile;
        return Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start child dotnet test process.");
    }

    private static async Task WaitForReadyFileAsync(
        string readyFile,
        Process child,
        TimeSpan timeout
    )
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (File.Exists(readyFile))
            {
                try
                {
                    string content = await File.ReadAllTextAsync(readyFile);
                    if (content.Contains("COMMITTED_5", StringComparison.Ordinal))
                    {
                        return;
                    }
                }
                catch (IOException)
                {
                    // Transient share violation on Windows while atomic move completes; retry.
                }
            }

            if (child.HasExited)
            {
                string stdout = await child.StandardOutput.ReadToEndAsync();
                string stderr = await child.StandardError.ReadToEndAsync();
                throw new InvalidOperationException(
                    $"Child process exited prematurely with code {child.ExitCode}.\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}"
                );
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"Timed out waiting for child ready file '{readyFile}'.");
    }
}
