using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class LocalJsonStorageConcurrencyTests
{
    private static readonly string[] ExpectedAfterKillIds = ["after-kill", "seed-1"];

    private string _tempDir = null!;
    private string _workerAssemblyPath = null!;
    private string? _desktopWorkerAssemblyPath;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "ovl-s3-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);

        _workerAssemblyPath = BuildCoreWorker(_tempDir);
        if (OperatingSystem.IsWindows())
        {
            _desktopWorkerAssemblyPath = TryBuildDesktopWorker(_tempDir);
        }
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Test]
    [Category("Slow")]
    public void ConcurrentThreadsDistinctKeysPreserveAllEditsAndZeroTempFilesRemain()
    {
        string path = CreateCaseFile("threads-distinct-history.json");
        var store = new LocalVehicleHistoryStore(path);

        const int threadCount = 6;
        const int upsertsPerThread = 12;
        const int deletesPerThread = 3;
        using var startBarrier = new Barrier(threadCount);
        var errors = new List<Exception>();

        Thread[] threads = Enumerable.Range(0, threadCount).Select(tid => new Thread(() =>
        {
            try
            {
                startBarrier.SignalAndWait();
                for (int i = 0; i < upsertsPerThread; i++)
                {
                    store.Upsert(MakeHistoryEntry($"t{tid}-k{i}", $"veh-{tid}", $"Title {tid}-{i}"));
                }

                for (int d = 0; d < deletesPerThread; d++)
                {
                    store.Delete($"t{tid}-k{d}");
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                lock (errors)
                {
                    errors.Add(ex);
                }
            }
        })).ToArray();

        foreach (Thread t in threads)
        {
            t.Start();
        }

        foreach (Thread t in threads)
        {
            t.Join();
        }

        Assert.That(errors, Is.Empty);
        IReadOnlyList<VehicleHistoryEntry> all = store.LoadAll();
        Assert.That(all, Has.Count.EqualTo(threadCount * (upsertsPerThread - deletesPerThread)));

        for (int tid = 0; tid < threadCount; tid++)
        {
            for (int d = 0; d < deletesPerThread; d++)
            {
                Assert.That(all.Any(e => e.EntryId == $"t{tid}-k{d}"), Is.False);
            }

            for (int i = deletesPerThread; i < upsertsPerThread; i++)
            {
                Assert.That(all.Any(e => e.EntryId == $"t{tid}-k{i}"), Is.True);
            }
        }

        AssertNoStagingTempFiles(path);
        Assert.That(File.Exists(path + ".lock"), Is.True);
    }

    [Test]
    public void ConcurrentThreadsSameKeyGuidedInvestigationIncrementsRevisionsSequentially()
    {
        string path = CreateCaseFile("threads-same-key-guided.json");
        var store = new LocalGuidedInvestigationStore(path);

        const int threadCount = 4;
        const int savesPerThread = 10;
        using var startBarrier = new Barrier(threadCount);
        var observedRevisions = new List<int>();
        var errors = new List<Exception>();

        Thread[] threads = Enumerable.Range(0, threadCount).Select(tid => new Thread(() =>
        {
            try
            {
                startBarrier.SignalAndWait();
                for (int i = 0; i < savesPerThread; i++)
                {
                    GuidedInvestigationRecord saved = store.Save(MakeGuidedRecord(
                        faultCode: "P0171",
                        ecu: "7E8",
                        sessionId: "sess-shared",
                        profileId: "veh-shared",
                        note: $"writer-{tid}-{i}"));
                    lock (observedRevisions)
                    {
                        observedRevisions.Add(saved.Revision);
                    }
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                lock (errors)
                {
                    errors.Add(ex);
                }
            }
        })).ToArray();

        foreach (Thread t in threads)
        {
            t.Start();
        }

        foreach (Thread t in threads)
        {
            t.Join();
        }

        Assert.That(errors, Is.Empty);
        Assert.That(observedRevisions.OrderBy(static r => r).ToArray(),
            Is.EqualTo(Enumerable.Range(1, threadCount * savesPerThread).ToArray()));

        IReadOnlyList<GuidedInvestigationRecord> all = store.LoadAll();
        Assert.That(all, Has.Count.EqualTo(1));
        Assert.That(all[0].Revision, Is.EqualTo(threadCount * savesPerThread));
        AssertNoStagingTempFiles(path);
    }

    [Test]
    public void ConcurrentThreadsSameKeyHistoryUpsertProducesSingleConsistentEntry()
    {
        string path = CreateCaseFile("threads-same-history.json");
        var store = new LocalVehicleHistoryStore(path);

        const int threadCount = 4;
        const int upsertsPerThread = 10;
        using var startBarrier = new Barrier(threadCount);
        var errors = new List<Exception>();

        Thread[] threads = Enumerable.Range(0, threadCount).Select(tid => new Thread(() =>
        {
            try
            {
                startBarrier.SignalAndWait();
                for (int i = 0; i < upsertsPerThread; i++)
                {
                    store.Upsert(MakeHistoryEntry("shared-id", "veh-shared", $"Title-{tid}-{i}"));
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                lock (errors)
                {
                    errors.Add(ex);
                }
            }
        })).ToArray();

        foreach (Thread t in threads)
        {
            t.Start();
        }

        foreach (Thread t in threads)
        {
            t.Join();
        }

        Assert.That(errors, Is.Empty);
        IReadOnlyList<VehicleHistoryEntry> all = store.LoadAll();
        Assert.That(all, Has.Count.EqualTo(1));
        Assert.That(all[0].EntryId, Is.EqualTo("shared-id"));
        Assert.That(all[0].Title, Does.StartWith("Title-"));
        AssertNoStagingTempFiles(path);
    }

    [Test]
    public void ParentPathOccupiedByRegularFileThrowsIoFailure()
    {
        string dir = Path.Combine(_tempDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string blockingFile = Path.Combine(dir, "not-a-directory");
        File.WriteAllText(blockingFile, "occupied");
        string impossibleTarget = Path.Combine(blockingFile, "history.json");

        var store = new LocalVehicleHistoryStore(impossibleTarget);
        LocalContextStorageException ex = Assert.Throws<LocalContextStorageException>(
            () => store.LoadAll())!;
        Assert.That(ex.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.IoFailure));
    }

    [Test]
    [Category("Slow")]
    public void RealChildProcessesConcurrentDistinctKeyUpsertsAndDeletesLoseZeroUpdates()
    {
        string path = CreateCaseFile("proc-distinct-history.json");
        const int workerCount = 4;
        const int upsertsPerWorker = 8;
        const int deletesPerWorker = 2;

        List<Process> workers = new(workerCount);
        try
        {
            for (int w = 0; w < workerCount; w++)
            {
                Process proc = StartWorker(
                    _workerAssemblyPath,
                    ["history-worker", path, w.ToString(System.Globalization.CultureInfo.InvariantCulture), upsertsPerWorker.ToString(System.Globalization.CultureInfo.InvariantCulture), deletesPerWorker.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
                workers.Add(proc);
            }

            foreach (Process proc in workers)
            {
                AssertWorkerSignal(proc, "READY");
            }

            foreach (Process proc in workers)
            {
                proc.StandardInput.WriteLine("GO");
                proc.StandardInput.Flush();
            }

            foreach (Process proc in workers)
            {
                Assert.That(proc.WaitForExit(30_000), Is.True, "Worker process timed out.");
                string stderr = proc.StandardError.ReadToEnd();
                Assert.That(proc.ExitCode, Is.EqualTo(0), $"Worker failed with stderr: {stderr}");
            }
        }
        finally
        {
            CleanupProcesses(workers);
        }

        var store = new LocalVehicleHistoryStore(path);
        IReadOnlyList<VehicleHistoryEntry> all = store.LoadAll();
        Assert.That(all, Has.Count.EqualTo(workerCount * (upsertsPerWorker - deletesPerWorker)));

        for (int w = 0; w < workerCount; w++)
        {
            for (int d = 0; d < deletesPerWorker; d++)
            {
                Assert.That(all.Any(e => e.EntryId == $"p{w}-k{d}"), Is.False);
            }

            for (int i = deletesPerWorker; i < upsertsPerWorker; i++)
            {
                Assert.That(all.Any(e => e.EntryId == $"p{w}-k{i}"), Is.True);
            }
        }

        AssertNoStagingTempFiles(path);
    }

    [Test]
    public void RealChildProcessesSameKeyGuidedSavePreservesAllRevisions()
    {
        string path = CreateCaseFile("proc-same-guided.json");
        const int workerCount = 4;
        const int savesPerWorker = 5;

        List<Process> workers = new(workerCount);
        try
        {
            for (int w = 0; w < workerCount; w++)
            {
                Process proc = StartWorker(
                    _workerAssemblyPath,
                    ["guided-same-worker", path, w.ToString(System.Globalization.CultureInfo.InvariantCulture), savesPerWorker.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
                workers.Add(proc);
            }

            foreach (Process proc in workers)
            {
                AssertWorkerSignal(proc, "READY");
            }

            foreach (Process proc in workers)
            {
                proc.StandardInput.WriteLine("GO");
                proc.StandardInput.Flush();
            }

            foreach (Process proc in workers)
            {
                Assert.That(proc.WaitForExit(30_000), Is.True, "Worker process timed out.");
                Assert.That(proc.ExitCode, Is.EqualTo(0), proc.StandardError.ReadToEnd());
            }
        }
        finally
        {
            CleanupProcesses(workers);
        }

        var store = new LocalGuidedInvestigationStore(path);
        IReadOnlyList<GuidedInvestigationRecord> all = store.LoadAll();
        Assert.That(all, Has.Count.EqualTo(1));
        Assert.That(all[0].Revision, Is.EqualTo(workerCount * savesPerWorker));
        AssertNoStagingTempFiles(path);
    }

    [Test]
    public void KilledChildProcessHoldingLockReleasesOsHandleSoWaitingWriterSucceeds()
    {
        string path = CreateCaseFile("proc-kill-lock.json");
        var seedStore = new LocalVehicleHistoryStore(path);
        seedStore.Upsert(MakeHistoryEntry("seed-1", "veh-1", "Seed"));

        using Process lockHolder = StartWorker(_workerAssemblyPath, ["hold-lock", path]);
        try
        {
            AssertWorkerSignal(lockHolder, "LOCKED");

            // Non-blocking check confirms lock is genuinely held across processes
            var zeroTimeoutStore = new LocalVehicleHistoryStore(
                path,
                new LocalJsonStoreOptions(lockTimeout: TimeSpan.Zero));
            LocalContextStorageException timeoutEx = Assert.Throws<LocalContextStorageException>(
                () => zeroTimeoutStore.LoadAll())!;
            Assert.That(timeoutEx.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.LockTimeout));

            // Launch a waiting writer with generous timeout, then forcibly kill the holder
            var waitingStore = new LocalVehicleHistoryStore(
                path,
                new LocalJsonStoreOptions(
                    lockTimeout: TimeSpan.FromSeconds(10),
                    lockPollInterval: TimeSpan.FromMilliseconds(10)));
            using var waiterStarted = new ManualResetEventSlim(false);
            Task<VehicleHistoryEntry> waitTask = Task.Run(() =>
            {
                waiterStarted.Set();
                return waitingStore.Upsert(MakeHistoryEntry("after-kill", "veh-1", "Recovered"));
            });

            Assert.That(waiterStarted.Wait(5_000), Is.True);
            lockHolder.Kill(entireProcessTree: true);
            Assert.That(lockHolder.WaitForExit(10_000), Is.True);

            VehicleHistoryEntry result = waitTask.GetAwaiter().GetResult();
            Assert.That(result.EntryId, Is.EqualTo("after-kill"));

            IReadOnlyList<VehicleHistoryEntry> entries = waitingStore.LoadAll();
            Assert.That(entries.Select(static e => e.EntryId), Is.EquivalentTo(ExpectedAfterKillIds));
            AssertNoStagingTempFiles(path);
        }
        finally
        {
            CleanupProcesses([lockHolder]);
        }
    }

    [Test]
    public void RealChildProcessesDesktopLocalResearchNoteStorePreserveAllDistinctEdits()
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(_desktopWorkerAssemblyPath))
        {
            Assert.Ignore("Desktop assembly not built or non-Windows environment.");
            return;
        }

        string path = CreateCaseFile("proc-desktop-notes.json");
        const int workerCount = 3;
        const int notesPerWorker = 6;
        List<Process> workers = new(workerCount);
        try
        {
            for (int w = 0; w < workerCount; w++)
            {
                Process proc = StartWorker(
                    _desktopWorkerAssemblyPath,
                    ["notes-worker", path, w.ToString(System.Globalization.CultureInfo.InvariantCulture), notesPerWorker.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
                workers.Add(proc);
            }

            foreach (Process proc in workers)
            {
                AssertWorkerSignal(proc, "READY");
            }

            foreach (Process proc in workers)
            {
                proc.StandardInput.WriteLine("GO");
                proc.StandardInput.Flush();
            }

            foreach (Process proc in workers)
            {
                Assert.That(proc.WaitForExit(30_000), Is.True, "Desktop worker timed out.");
                Assert.That(proc.ExitCode, Is.EqualTo(0), proc.StandardError.ReadToEnd());
            }
        }
        finally
        {
            CleanupProcesses(workers);
        }

        string json = File.ReadAllText(path);
        for (int w = 0; w < workerCount; w++)
        {
            Assert.That(json, Does.Not.Contain($"\"n{w}-0\""));
            for (int i = 1; i < notesPerWorker; i++)
            {
                Assert.That(json, Does.Contain($"\"n{w}-{i}\""));
            }
        }

        AssertNoStagingTempFiles(path);
    }

    [Test]
    [Category("Slow")]
    public void DesktopLocalResearchNoteStoreEnforcesBoundsValidationAndErrorHandling()
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(_desktopWorkerAssemblyPath))
        {
            Assert.Ignore("Desktop assembly not built or non-Windows environment.");
            return;
        }

        string dir = Path.Combine(_tempDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        using Process proc = StartWorker(_desktopWorkerAssemblyPath, ["notes-negative", dir]);
        try
        {
            Assert.That(proc.WaitForExit(30_000), Is.True, "Desktop negative worker timed out.");
            string stderr = proc.StandardError.ReadToEnd();
            Assert.That(proc.ExitCode, Is.EqualTo(0), $"Desktop negative worker failed: {stderr}");
        }
        finally
        {
            CleanupProcesses([proc]);
        }
    }

    [Test]
    public void LockTimeoutThrowsTypedExceptionWithoutAlteringTargetFile()
    {
        string path = CreateCaseFile("lock-timeout.json");
        var writer = new LocalVehicleHistoryStore(path);
        writer.Upsert(MakeHistoryEntry("existing", "veh-1", "Original"));
        byte[] beforeHash = Sha256(path);

        using var externalLock = new FileStream(
            path + ".lock",
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None);

        var timedOutStore = new LocalVehicleHistoryStore(
            path,
            new LocalJsonStoreOptions(
                lockTimeout: TimeSpan.FromMilliseconds(45),
                lockPollInterval: TimeSpan.FromMilliseconds(10)));

        LocalContextStorageException readEx = Assert.Throws<LocalContextStorageException>(
            () => timedOutStore.LoadAll())!;
        Assert.That(readEx.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.LockTimeout));
        Assert.That(readEx.FilePath, Is.EqualTo(Path.GetFullPath(path)));

        LocalContextStorageException writeEx = Assert.Throws<LocalContextStorageException>(
            () => timedOutStore.Upsert(MakeHistoryEntry("blocked", "veh-1", "Blocked")))!;
        Assert.That(writeEx.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.LockTimeout));

        Assert.That(Sha256(path), Is.EqualTo(beforeHash));
        AssertNoStagingTempFiles(path);
    }

    [Test]
    public void CancellationWorksPreCancelledWhileWaitingOnLockAndDuringStaging()
    {
        string path = CreateCaseFile("cancellation.json");
        var store = new LocalVehicleHistoryStore(
            path,
            new LocalJsonStoreOptions(
                lockTimeout: TimeSpan.FromSeconds(10),
                lockPollInterval: TimeSpan.FromMilliseconds(15)));
        store.Upsert(MakeHistoryEntry("base-1", "veh-1", "Base"));
        byte[] beforeHash = Sha256(path);

        // 1. Pre-cancelled token
        using var preCancelled = new CancellationTokenSource();
        preCancelled.Cancel();
        LocalContextStorageException preEx = Assert.Throws<LocalContextStorageException>(
            () => store.LoadAll(preCancelled.Token))!;
        Assert.That(preEx.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.Cancelled));

        // 2. Cancelled while waiting on contended lock
        using (var externalLock = new FileStream(
            path + ".lock",
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None))
        {
            using var waitCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(40));
            LocalContextStorageException waitEx = Assert.Throws<LocalContextStorageException>(
                () => store.Upsert(MakeHistoryEntry("w", "veh-1", "W"), waitCts.Token))!;
            Assert.That(waitEx.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.Cancelled));
        }

        // 3. Cancelled deterministically during staging before File.Move
        using var stageCts = new CancellationTokenSource();
        store.StorageFile.WriteStageHook = (stage, _) =>
        {
            if (stage == AtomicLockedJsonFile.StageBeforeMove)
            {
                stageCts.Cancel();
            }
        };

        try
        {
            LocalContextStorageException stageEx = Assert.Throws<LocalContextStorageException>(
                () => store.Upsert(MakeHistoryEntry("stage-cancel", "veh-1", "S"), stageCts.Token))!;
            Assert.That(stageEx.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.Cancelled));
        }
        finally
        {
            store.StorageFile.WriteStageHook = null;
        }

        Assert.That(Sha256(path), Is.EqualTo(beforeHash));
        AssertNoStagingTempFiles(path);
    }

    [Test]
    public void BoundedReadEnforcesExactMaxReadBytesBoundaryWithoutReadingEntireOversizedFile()
    {
        string path = CreateCaseFile("bounded-read.json");
        const int maxBytes = 1024;

        // Valid payload <= maxBytes succeeds
        var exactStore = new LocalVehicleHistoryStore(
            path,
            new LocalJsonStoreOptions(maxReadBytes: maxBytes));
        exactStore.Upsert(MakeHistoryEntry("e1", "veh-1", "Short"));
        Assert.That(new FileInfo(path).Length, Is.LessThan(maxBytes));

        // Exact boundary file: pad valid JSON with trailing spaces to equal maxBytes
        byte[] currentBytes = File.ReadAllBytes(path);
        byte[] exactBoundary = new byte[maxBytes];
        Array.Copy(currentBytes, exactBoundary, currentBytes.Length);
        Array.Fill(exactBoundary, (byte)' ', currentBytes.Length, maxBytes - currentBytes.Length);
        File.WriteAllBytes(path, exactBoundary);

        Assert.That(exactStore.LoadAll(), Has.Count.EqualTo(1));

        // maxBytes + 1 bytes fails with FileTooLarge
        byte[] oversized = new byte[maxBytes + 1];
        Array.Copy(exactBoundary, oversized, maxBytes);
        oversized[maxBytes] = (byte)' ';
        File.WriteAllBytes(path, oversized);
        byte[] oversizedHash = Sha256(path);

        LocalContextStorageException readEx = Assert.Throws<LocalContextStorageException>(
            () => exactStore.LoadAll())!;
        Assert.That(readEx.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.FileTooLarge));

        LocalContextStorageException writeEx = Assert.Throws<LocalContextStorageException>(
            () => exactStore.Upsert(MakeHistoryEntry("e2", "veh-1", "Blocked")))!;
        Assert.That(writeEx.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.FileTooLarge));

        // Original oversized file preserved untouched
        Assert.That(Sha256(path), Is.EqualTo(oversizedHash));
    }

    [TestCase("{broken")]
    [TestCase("not valid json")]
    [TestCase("{}")]
    [TestCase("[1, 2,")]
    public void MalformedJsonThrowsMalformedJsonAndPreservesDamagedFile(string damagedContent)
    {
        string path = CreateCaseFile($"malformed-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, damagedContent, Encoding.UTF8);
        byte[] damagedHash = Sha256(path);

        var historyStore = new LocalVehicleHistoryStore(path);
        LocalContextStorageException histReadEx = Assert.Throws<LocalContextStorageException>(
            () => historyStore.LoadAll())!;
        Assert.That(histReadEx.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.MalformedJson));

        LocalContextStorageException histWriteEx = Assert.Throws<LocalContextStorageException>(
            () => historyStore.Upsert(MakeHistoryEntry("e1", "veh-1", "NoOverwrite")))!;
        Assert.That(histWriteEx.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.MalformedJson));

        Assert.That(Sha256(path), Is.EqualTo(damagedHash));
        AssertNoStagingTempFiles(path);
    }

    [Test]
    public void InvalidUtf8BytesThrowMalformedJsonAndPreserveFile()
    {
        string path = CreateCaseFile("invalid-utf8.json");
        File.WriteAllBytes(path, [0x5B, 0xFF, 0xFE, 0x5D]);
        byte[] damagedHash = Sha256(path);

        var store = new LocalGuidedInvestigationStore(path);
        LocalContextStorageException ex = Assert.Throws<LocalContextStorageException>(
            () => store.LoadAll())!;
        Assert.That(ex.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.MalformedJson));
        Assert.That(Sha256(path), Is.EqualTo(damagedHash));
    }

    [Test]
    public void SemanticValidationDistinguishesInvalidContentFromEmptyAndWhitespace()
    {
        string emptyPath = CreateCaseFile("empty-whitespace.json");
        var historyStore = new LocalVehicleHistoryStore(emptyPath);
        Assert.That(historyStore.LoadAll(), Is.Empty);

        File.WriteAllBytes(emptyPath, []);
        Assert.That(historyStore.LoadAll(), Is.Empty);

        File.WriteAllText(emptyPath, "   \r\n\t  ", Encoding.UTF8);
        Assert.That(historyStore.LoadAll(), Is.Empty);

        // UTF-8 BOM + whitespace
        File.WriteAllBytes(emptyPath, [0xEF, 0xBB, 0xBF, (byte)' ', (byte)'\n']);
        Assert.That(historyStore.LoadAll(), Is.Empty);

        // Invalid semantic content cases must NOT be treated as empty
        string[] invalidPayloads =
        [
            "null",
            "[null]",
            """[{"EntryId":"1","FormatVersion":"ovl.vehicle-history.v99","VehicleProfileId":"v","VehicleSummary":"s","EntryKind":0,"EntrySource":"src","Title":"t","Notes":"n","ReferenceCategory":0,"ReferenceTier":0,"AssociatedDtcs":[],"CreatedUtc":"2026-01-01"}]""",
            """[{"EntryId":"   ","FormatVersion":"ovl.vehicle-history.v1","VehicleProfileId":"v","VehicleSummary":"s","EntryKind":0,"EntrySource":"src","Title":"t","Notes":"n","ReferenceCategory":0,"ReferenceTier":0,"AssociatedDtcs":[],"CreatedUtc":"2026-01-01"}]""",
            """[{"EntryId":"1","FormatVersion":"ovl.vehicle-history.v1","VehicleProfileId":"v","VehicleSummary":"s","EntryKind":999,"EntrySource":"src","Title":"t","Notes":"n","ReferenceCategory":0,"ReferenceTier":0,"AssociatedDtcs":[],"CreatedUtc":"2026-01-01"}]""",
        ];

        foreach (string payload in invalidPayloads)
        {
            string badPath = CreateCaseFile($"invalid-content-{Guid.NewGuid():N}.json");
            File.WriteAllText(badPath, payload, Encoding.UTF8);
            byte[] badHash = Sha256(badPath);

            var badStore = new LocalVehicleHistoryStore(badPath);
            LocalContextStorageException ex = Assert.Throws<LocalContextStorageException>(
                () => badStore.LoadAll())!;
            Assert.That(ex.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.InvalidContent));
            Assert.That(Sha256(badPath), Is.EqualTo(badHash));
        }

        // Guided store invalid revision / missing FaultCode
        string guidedBadPath = CreateCaseFile("guided-invalid.json");
        File.WriteAllText(
            guidedBadPath,
            """[{"FormatVersion":"ovl.guided-investigation.v1","FaultCode":"P0171","ReportingEcu":"7E8","SessionId":"s","VehicleProfileId":"v","VehicleContextSummary":"c","KnowledgeVersion":"1","DefinitionVersion":"none","LinkedAppendIndices":[],"Hypotheses":[],"ConclusionNote":"","Revision":0,"SavedUtc":"2026-01-01"}]""",
            Encoding.UTF8);
        var guidedBadStore = new LocalGuidedInvestigationStore(guidedBadPath);
        LocalContextStorageException guidedEx = Assert.Throws<LocalContextStorageException>(
            () => guidedBadStore.LoadAll())!;
        Assert.That(guidedEx.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.InvalidContent));
    }

    [Test]
    public void ReadOnlyTargetOrLockFileThrowsPermissionDeniedImmediatelyAndPreservesOriginal()
    {
        string path = CreateCaseFile("readonly-target.json");
        var store = new LocalVehicleHistoryStore(
            path,
            new LocalJsonStoreOptions(lockTimeout: TimeSpan.FromSeconds(10)));
        store.Upsert(MakeHistoryEntry("keep", "veh-1", "Keep"));
        byte[] originalHash = Sha256(path);

        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            // Reads still succeed on a read-only target
            Assert.That(store.LoadAll(), Has.Count.EqualTo(1));

            // Writes fail with PermissionDenied (not LockTimeout) and clean up temp file
            LocalContextStorageException ex = Assert.Throws<LocalContextStorageException>(
                () => store.Upsert(MakeHistoryEntry("new", "veh-1", "Blocked")))!;
            Assert.That(ex.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.PermissionDenied));
            Assert.That(Sha256(path), Is.EqualTo(originalHash));
            AssertNoStagingTempFiles(path);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }

        // Read-only lock file fails immediately with PermissionDenied instead of spinning until LockTimeout
        string lockPath = path + ".lock";
        File.SetAttributes(lockPath, FileAttributes.ReadOnly);
        try
        {
            var sw = Stopwatch.StartNew();
            LocalContextStorageException lockEx = Assert.Throws<LocalContextStorageException>(
                () => store.LoadAll())!;
            sw.Stop();
            Assert.That(lockEx.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.PermissionDenied));
            Assert.That(sw.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            File.SetAttributes(lockPath, FileAttributes.Normal);
        }
    }

    [Test]
    public void FaultInjectionDuringStagingAndReplaceCleansOnlyOwnTempFileAndPreservesTarget()
    {
        string path = CreateCaseFile("fault-injection.json");
        var store = new LocalVehicleHistoryStore(path);
        store.Upsert(MakeHistoryEntry("orig", "veh-1", "Original"));
        byte[] originalHash = Sha256(path);

        // Unrelated pre-existing temp file must NOT be deleted by our cleanup
        string unrelatedTempPath = path + ".unrelated.tmp";
        File.WriteAllText(unrelatedTempPath, "keep-me");

        string[] stages =
        [
            AtomicLockedJsonFile.StageBeforeTempCreate,
            AtomicLockedJsonFile.StageBeforeTempWrite,
            AtomicLockedJsonFile.StageBeforeFlush,
            AtomicLockedJsonFile.StageBeforeMove,
        ];

        foreach (string failStage in stages)
        {
            store.StorageFile.WriteStageHook = (stage, _) =>
            {
                if (stage == failStage)
                {
                    throw new IOException($"Simulated failure at {failStage}");
                }
            };

            try
            {
                LocalContextStorageException ex = Assert.Throws<LocalContextStorageException>(
                    () => store.Upsert(MakeHistoryEntry("fail-" + failStage, "veh-1", "Fail")))!;
                Assert.That(ex.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.IoFailure));
            }
            finally
            {
                store.StorageFile.WriteStageHook = null;
            }

            Assert.That(Sha256(path), Is.EqualTo(originalHash));
            Assert.That(File.Exists(unrelatedTempPath), Is.True);

            string dir = Path.GetDirectoryName(path)!;
            string prefix = Path.GetFileName(path) + ".";
            string[] leftoverTemps = Directory.GetFiles(dir, prefix + "*.tmp")
                .Where(f => !string.Equals(f, unrelatedTempPath, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            Assert.That(leftoverTemps, Is.Empty, $"Temp file leaked at stage {failStage}");
        }
    }

    [Test]
    [Category("Slow")]
    public void BackwardCompatibilityWithExistingValidJsonFilesAndRetentionCaps()
    {
        // Legacy valid JSON with UTF-8 BOM and omitted optional RelatedSessionIds / empty AssociatedDtcs
        string guidedPath = CreateCaseFile("legacy-guided.json");
        const string legacyGuidedJson =
            """[{"FormatVersion":"ovl.guided-investigation.v1","FaultCode":"P0171","ReportingEcu":"7E8","SessionId":"s1","VehicleProfileId":"veh1","VehicleContextSummary":"Legacy","KnowledgeVersion":"v1","DefinitionVersion":"none","LinkedAppendIndices":[1,2],"Hypotheses":[{"HypothesisId":"h1","Title":"Air leak","Status":1,"UserNote":"Checked"}],"ConclusionNote":"Legacy note","Revision":3,"SavedUtc":"2026-01-01 00:00:00 UTC"}]""";
        byte[] bomPlusJson = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(legacyGuidedJson)];
        File.WriteAllBytes(guidedPath, bomPlusJson);

        var guidedStore = new LocalGuidedInvestigationStore(guidedPath);
        GuidedInvestigationRecord? loaded = guidedStore.FindMatch("P0171", "7E8", "s1", "veh1");
        Assert.That(loaded, Is.Not.Null);
        Assert.That(loaded!.Revision, Is.EqualTo(3));
        Assert.That(loaded.RelatedSessionIds, Is.Null);

        GuidedInvestigationRecord updated = guidedStore.Save(loaded with { ConclusionNote = "Updated" });
        Assert.That(updated.Revision, Is.EqualTo(4));

        // Verify caps: a full history refuses a new entry, Guided = 200 keeps the newest (pre-seed N-5, then 5 or 10 through the store)
        string histCapPath = CreateCaseFile("cap-history.json");
        List<VehicleHistoryEntry> seedHist = Enumerable.Range(0, LocalVehicleHistoryStore.MaxEntries - 5)
            .Select(i => MakeHistoryEntry($"id-{i}", "veh-cap", $"Title {i}"))
            .ToList();
        File.WriteAllText(histCapPath, System.Text.Json.JsonSerializer.Serialize(seedHist));
        var histCapStore = new LocalVehicleHistoryStore(histCapPath);
        for (int i = LocalVehicleHistoryStore.MaxEntries - 5; i < LocalVehicleHistoryStore.MaxEntries; i++)
        {
            histCapStore.Upsert(MakeHistoryEntry($"id-{i}", "veh-cap", $"Title {i}"));
        }

        Assert.Throws<LocalContextStorageException>(() => histCapStore.Upsert(MakeHistoryEntry("one-more", "veh-cap", "Title")));
        IReadOnlyList<VehicleHistoryEntry> histItems = histCapStore.LoadAll();
        Assert.That(histItems, Has.Count.EqualTo(LocalVehicleHistoryStore.MaxEntries));
        Assert.That(histItems[0].EntryId, Is.EqualTo($"id-{LocalVehicleHistoryStore.MaxEntries - 1}"));

        string guidedCapPath = CreateCaseFile("cap-guided.json");
        List<GuidedInvestigationRecord> seedGuided = Enumerable.Range(0, LocalGuidedInvestigationStore.MaxRecords - 5)
            .Select(i => MakeGuidedRecord($"P{i:D4}", "7E8", $"s-{i}", "veh-cap", $"Note {i}") with { SavedUtc = "2026-12-17 00:00:00 UTC" })
            .ToList();
        File.WriteAllText(guidedCapPath, System.Text.Json.JsonSerializer.Serialize(seedGuided));
        var guidedCapStore = new LocalGuidedInvestigationStore(guidedCapPath);
        for (int i = LocalGuidedInvestigationStore.MaxRecords - 5; i < LocalGuidedInvestigationStore.MaxRecords + 5; i++)
        {
            guidedCapStore.Save(MakeGuidedRecord($"P{i:D4}", "7E8", $"s-{i}", "veh-cap", $"Note {i}"));
        }

        IReadOnlyList<GuidedInvestigationRecord> guidedItems = guidedCapStore.LoadAll();
        Assert.That(guidedItems, Has.Count.EqualTo(LocalGuidedInvestigationStore.MaxRecords));
        Assert.That(guidedItems[0].FaultCode, Is.EqualTo($"P{LocalGuidedInvestigationStore.MaxRecords + 4:D4}"));

        // Lock file remains persistent across reads and writes
        string lockPath = histCapPath + ".lock";
        DateTime createdBefore = File.GetCreationTimeUtc(lockPath);
        _ = histCapStore.LoadAll();
        histCapStore.Delete("id-0");
        Assert.That(File.Exists(lockPath), Is.True);
        Assert.That(File.GetCreationTimeUtc(lockPath), Is.EqualTo(createdBefore));
    }

    private string CreateCaseFile(string fileName)
    {
        string dir = Path.Combine(_tempDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, fileName);
    }

    private static void AssertNoStagingTempFiles(string targetPath)
    {
        string dir = Path.GetDirectoryName(targetPath)!;
        string prefix = Path.GetFileName(targetPath) + ".";
        string[] temps = Directory.GetFiles(dir, prefix + "*.tmp");
        Assert.That(temps, Is.Empty);
    }

    private static byte[] Sha256(string path) => SHA256.HashData(File.ReadAllBytes(path));

    private static VehicleHistoryEntry MakeHistoryEntry(string entryId, string profileId, string title) =>
        new(
            EntryId: entryId,
            FormatVersion: VehicleHistoryEntry.SupportedFormatVersion,
            VehicleProfileId: profileId,
            VehicleSummary: "2012 Synthetic Sedan",
            EntryKind: VehicleHistoryEntryKind.MaintenanceEvent,
            EntrySource: "SyntheticTest",
            RecordedTimestampUtc: null,
            UserEventDate: "2026-12-17",
            Title: title,
            Notes: string.Empty,
            SessionId: null,
            WorkspaceRoot: null,
            EvidenceDigest: null,
            ReferenceCategory: ReferenceRecordingCategory.None,
            ReferenceTier: ReferenceValidationTier.UserDesignated,
            OperatingConditions: null,
            AssociatedDtcs: ImmutableArray<string>.Empty,
            CreatedUtc: "2026-12-17 00:00:00 UTC");

    private static GuidedInvestigationRecord MakeGuidedRecord(
        string faultCode,
        string ecu,
        string sessionId,
        string profileId,
        string note) =>
        new(
            FormatVersion: GuidedInvestigationRecord.SupportedFormatVersion,
            FaultCode: faultCode,
            ReportingEcu: ecu,
            SessionId: sessionId,
            VehicleProfileId: profileId,
            VehicleContextSummary: "2012 Synthetic Sedan",
            KnowledgeVersion: "v1",
            DefinitionVersion: "none",
            LinkedAppendIndices: [1L],
            Hypotheses: [new("h1", "Hyp 1", InvestigationHypothesisStatus.Supported, note)],
            ConclusionNote: note,
            Revision: 1,
            SavedUtc: string.Empty);

    private static void AssertWorkerSignal(Process proc, string expected)
    {
        string? line = proc.StandardOutput.ReadLineAsync()
            .WaitAsync(TimeSpan.FromSeconds(15))
            .GetAwaiter()
            .GetResult();
        if (!string.Equals(line, expected, StringComparison.Ordinal))
        {
            string stderr = proc.HasExited ? proc.StandardError.ReadToEnd() : "<process still running>";
            Assert.Fail($"Expected worker signal '{expected}', got '{line ?? "<EOF>"}'. Stderr: {stderr}");
        }
    }

    private static Process StartWorker(string workerDllPath, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("exec");
        psi.ArgumentList.Add(workerDllPath);
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        var proc = new Process { StartInfo = psi };
        if (!proc.Start())
        {
            throw new InvalidOperationException("Failed to start worker process.");
        }

        return proc;
    }

    private static void CleanupProcesses(IReadOnlyList<Process> processes)
    {
        foreach (Process proc in processes)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(5_000);
                }
            }
            catch (InvalidOperationException)
            {
                // Process never started or already exited.
            }
            finally
            {
                proc.Dispose();
            }
        }
    }

    private static string BuildCoreWorker(string rootDir)
    {
        string workerDir = Path.Combine(rootDir, "core-worker");
        Directory.CreateDirectory(workerDir);
        string coreDllPath = typeof(LocalVehicleHistoryStore).Assembly.Location;

        File.WriteAllText(
            Path.Combine(workerDir, "CoreWorker.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <RestorePackagesWithLockFile>false</RestorePackagesWithLockFile>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="{coreDllPath}" />
              </ItemGroup>
            </Project>
            """);

        File.WriteAllText(
            Path.Combine(workerDir, "Program.cs"),
            """
            using System.Collections.Immutable;
            using System.Globalization;
            using OpenVehicleLab.Core.Diagnostics;

            string mode = args[0];
            if (mode == "hold-lock")
            {
                string targetPath = args[1];
                using var lockStream = new FileStream(
                    targetPath + ".lock",
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None);
                Console.WriteLine("LOCKED");
                Console.Out.Flush();
                Console.In.ReadLine();
                return 0;
            }

            if (mode == "history-worker")
            {
                string path = args[1];
                int workerId = int.Parse(args[2], CultureInfo.InvariantCulture);
                int upserts = int.Parse(args[3], CultureInfo.InvariantCulture);
                int deletes = int.Parse(args[4], CultureInfo.InvariantCulture);
                var store = new LocalVehicleHistoryStore(path, new LocalJsonStoreOptions(lockTimeout: TimeSpan.FromSeconds(20)));
                Console.WriteLine("READY");
                Console.Out.Flush();
                if (Console.In.ReadLine() != "GO")
                {
                    return 2;
                }

                for (int i = 0; i < upserts; i++)
                {
                    store.Upsert(new VehicleHistoryEntry(
                        $"p{workerId}-k{i}",
                        VehicleHistoryEntry.SupportedFormatVersion,
                        $"veh-{workerId}",
                        "2012 Synthetic Sedan",
                        VehicleHistoryEntryKind.MaintenanceEvent,
                        "ChildWorker",
                        null,
                        "2026-12-17",
                        $"Entry {workerId}-{i}",
                        string.Empty,
                        null,
                        null,
                        null,
                        ReferenceRecordingCategory.None,
                        ReferenceValidationTier.UserDesignated,
                        null,
                        ImmutableArray<string>.Empty,
                        string.Empty));
                }

                for (int d = 0; d < deletes; d++)
                {
                    store.Delete($"p{workerId}-k{d}");
                }

                return 0;
            }

            if (mode == "guided-same-worker")
            {
                string path = args[1];
                int workerId = int.Parse(args[2], CultureInfo.InvariantCulture);
                int saves = int.Parse(args[3], CultureInfo.InvariantCulture);
                var store = new LocalGuidedInvestigationStore(path, new LocalJsonStoreOptions(lockTimeout: TimeSpan.FromSeconds(20)));
                Console.WriteLine("READY");
                Console.Out.Flush();
                if (Console.In.ReadLine() != "GO")
                {
                    return 2;
                }

                for (int i = 0; i < saves; i++)
                {
                    store.Save(new GuidedInvestigationRecord(
                        GuidedInvestigationRecord.SupportedFormatVersion,
                        "P0171",
                        "7E8",
                        "sess-proc",
                        "veh-proc",
                        "2012 Synthetic Sedan",
                        "v1",
                        "none",
                        [1L],
                        [],
                        $"worker-{workerId}-save-{i}",
                        1,
                        string.Empty));
                }

                return 0;
            }

            return 1;
            """);

        RunDotnetBuild(workerDir, "CoreWorker.csproj");
        return Path.Combine(workerDir, "bin", "Release", "net10.0", "CoreWorker.dll");
    }

    private static string? TryBuildDesktopWorker(string rootDir)
    {
        string repoRoot = TestPaths.FindRepositoryRoot();
        string config = TestPaths.GetBuildConfiguration();
        string desktopDllPath = Path.Combine(
            repoRoot,
            "src",
            "OpenVehicleLab.Desktop",
            "bin",
            config,
            "net10.0-windows",
            "OpenVehicleLab.Desktop.dll");
        if (!File.Exists(desktopDllPath))
        {
            return null;
        }

        string workerDir = Path.Combine(rootDir, "desktop-worker");
        Directory.CreateDirectory(workerDir);
        string coreDllPath = typeof(LocalVehicleHistoryStore).Assembly.Location;
        string sqliteDllPath = Path.Combine(
            repoRoot,
            "src",
            "OpenVehicleLab.Storage.Sqlite",
            "bin",
            config,
            "net10.0",
            "OpenVehicleLab.Storage.Sqlite.dll");

        File.WriteAllText(
            Path.Combine(workerDir, "DesktopWorker.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0-windows</TargetFramework>
                <UseWPF>true</UseWPF>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <RestorePackagesWithLockFile>false</RestorePackagesWithLockFile>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="{coreDllPath}" />
                <Reference Include="{sqliteDllPath}" />
                <Reference Include="{desktopDllPath}" />
              </ItemGroup>
            </Project>
            """);

        File.WriteAllText(
            Path.Combine(workerDir, "Program.cs"),
            """
            using System.Globalization;
            using System.IO;
            using OpenVehicleLab.Core.Diagnostics;
            using OpenVehicleLab.Desktop;

            string mode = args[0];
            if (mode == "notes-worker")
            {
                string path = args[1];
                int workerId = int.Parse(args[2], CultureInfo.InvariantCulture);
                int count = int.Parse(args[3], CultureInfo.InvariantCulture);
                var store = new LocalResearchNoteStore(path, new LocalJsonStoreOptions(lockTimeout: TimeSpan.FromSeconds(20)));
                Console.WriteLine("READY");
                Console.Out.Flush();
                if (Console.In.ReadLine() != "GO")
                {
                    return 2;
                }

                for (int i = 0; i < count; i++)
                {
                    store.SaveNote(new LocalResearchNote(
                        $"n{workerId}-{i}",
                        "2026-12-17 00:00",
                        "P0171",
                        "2012 Synthetic Sedan",
                        "sess-1",
                        $"Note {workerId}-{i}",
                        "https://example.com",
                        "Summary",
                        "Body"));
                }

                store.DeleteNote($"n{workerId}-0");
                return 0;
            }

            if (mode == "notes-negative")
            {
                string dir = args[1];
                void ExpectError(Action action, LocalContextStorageErrorKind expected)
                {
                    try
                    {
                        action();
                        throw new InvalidOperationException($"Expected {expected} but succeeded.");
                    }
                    catch (LocalContextStorageException ex) when (ex.ErrorKind == expected)
                    {
                    }
                }

                string malPath = Path.Combine(dir, "mal.json");
                File.WriteAllText(malPath, "{bad");
                var malStore = new LocalResearchNoteStore(malPath);
                ExpectError(() => malStore.LoadAll(), LocalContextStorageErrorKind.MalformedJson);
                ExpectError(() => malStore.DeleteNote("x"), LocalContextStorageErrorKind.MalformedJson);
                if (File.ReadAllText(malPath) != "{bad")
                {
                    throw new InvalidOperationException("Malformed note file was modified.");
                }

                string invPath = Path.Combine(dir, "null.json");
                File.WriteAllText(invPath, "null");
                ExpectError(() => new LocalResearchNoteStore(invPath).LoadAll(), LocalContextStorageErrorKind.InvalidContent);

                string bigPath = Path.Combine(dir, "big.json");
                File.WriteAllText(bigPath, new string(' ', 200));
                ExpectError(
                    () => new LocalResearchNoteStore(bigPath, new LocalJsonStoreOptions(maxReadBytes: 128)).LoadAll(),
                    LocalContextStorageErrorKind.FileTooLarge);

                string roPath = Path.Combine(dir, "ro.json");
                var roStore = new LocalResearchNoteStore(roPath);
                roStore.SaveNote(new LocalResearchNote("r1", "2026-12-17", null, "veh", null, "t", "", "f", "n"));
                File.SetAttributes(roPath, FileAttributes.ReadOnly);
                try
                {
                    ExpectError(
                        () => roStore.SaveNote(new LocalResearchNote("r2", "2026-12-17", null, "veh", null, "t2", "", "f", "n")),
                        LocalContextStorageErrorKind.PermissionDenied);
                }
                finally
                {
                    File.SetAttributes(roPath, FileAttributes.Normal);
                }

                return 0;
            }

            return 1;
            """);

        RunDotnetBuild(workerDir, "DesktopWorker.csproj");
        return Path.Combine(workerDir, "bin", "Release", "net10.0-windows", "DesktopWorker.dll");
    }

    private static void RunDotnetBuild(string workingDir, string projectFile)
    {
        string appDataDir = Path.Combine(workingDir, "appdata");
        Directory.CreateDirectory(appDataDir);
        string nugetDir = Path.Combine(appDataDir, "NuGet");
        Directory.CreateDirectory(nugetDir);
        string nugetConfig = Path.Combine(nugetDir, "NuGet.Config");
        File.WriteAllText(
            nugetConfig,
            """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
              </packageSources>
            </configuration>
            """);

        RunDotnetStep(
            workingDir,
            appDataDir,
            ["restore", projectFile, "--configfile", nugetConfig, "--disable-build-servers"]);

        RunDotnetStep(
            workingDir,
            appDataDir,
            ["build", projectFile, "-c", "Release", "--no-restore", "--disable-build-servers", "-m:1"]);
    }

    private static void RunDotnetStep(string workingDir, string appDataDir, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.Environment["APPDATA"] = appDataDir;
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start dotnet.");
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        if (!proc.WaitForExit(60_000) || proc.ExitCode != 0)
        {
            throw new InvalidOperationException($"Failed running dotnet {string.Join(' ', args)}:\n{stdout}\n{stderr}");
        }
    }
}
