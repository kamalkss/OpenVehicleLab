using System.Collections.Immutable;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.Sessions;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Tests.Sessions;

[TestFixture]
public sealed class SessionIdentityAndSwitchingTests
{
    private static readonly string[] ExpectedOrderedSessionIds = ["alpha-01", "beta-02"];
    private static readonly string[] ExpectedAlphaSessionId = ["alpha"];
    private static readonly object WpfAppLock = new();
    private string _tempRoot = string.Empty;

    [SetUp]
    public void SetUp()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ovl-d4-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    [TearDown]
    public void TearDown()
    {
        if (!string.IsNullOrWhiteSpace(_tempRoot) && Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Test]
    public async Task ListSessionIdsAndReferencesDiscoverSessionOvlSqliteAndIgnoreLegacyFilename()
    {
        string workspace = Path.Combine(_tempRoot, "ws-fa1");
        await RecordSyntheticSessionAsync(workspace, "alpha-01", useTimeSeries: false).ConfigureAwait(false);
        await RecordSyntheticSessionAsync(workspace, "beta-02", useTimeSeries: true).ConfigureAwait(false);

        // Create a decoy folder containing the old wrong filename "session.sqlite" (F-A1).
        string legacyDecoyDir = Path.Combine(workspace, "sessions", "legacy-decoy");
        Directory.CreateDirectory(legacyDecoyDir);
        await File.WriteAllTextAsync(Path.Combine(legacyDecoyDir, "session.sqlite"), "decoy").ConfigureAwait(false);

        // Create an invalid session ID directory containing session.ovl.sqlite; it must be ignored.
        string invalidIdDir = Path.Combine(workspace, "sessions", "invalid session id");
        Directory.CreateDirectory(invalidIdDir);
        await File.WriteAllTextAsync(Path.Combine(invalidIdDir, WorkspacePaths.DatabaseFileName), "decoy").ConfigureAwait(false);

        IReadOnlyList<string> ids = DesktopSessionService.ListSessionIds(workspace);
        Assert.That(ids, Is.EqualTo(ExpectedOrderedSessionIds));

        IReadOnlyList<SessionReference> refs = DesktopSessionService.ListSessionReferences(workspace + Path.DirectorySeparatorChar);
        Assert.That(refs, Has.Count.EqualTo(2));
        string expectedNormalized = SessionReference.NormalizeWorkspaceRoot(workspace);
        Assert.That(refs[0], Is.EqualTo(new SessionReference(expectedNormalized, "alpha-01")));
        Assert.That(refs[1], Is.EqualTo(new SessionReference(expectedNormalized, "beta-02")));
    }

    [Test]
    public void TryResolveFromDatabaseFileAcceptsSessionOvlSqliteAndRejectsWrongFilenamesOrInvalidLayouts()
    {
        string workspace = Path.Combine(_tempRoot, "ws-resolve");
        string validDb = WorkspacePaths.GetDatabasePath(workspace, "run_01");

        bool resolvedValid = DesktopSessionService.TryResolveFromDatabaseFile(validDb, out string outWs, out string outId);
        Assert.That(resolvedValid, Is.True);
        Assert.That(outWs, Is.EqualTo(SessionReference.NormalizeWorkspaceRoot(workspace)));
        Assert.That(outId, Is.EqualTo("run_01"));

        string legacyDb = Path.Combine(workspace, "sessions", "run_01", "session.sqlite");
        Assert.That(DesktopSessionService.TryResolveFromDatabaseFile(legacyDb, out _, out _), Is.False);

        string wrongParent = Path.Combine(workspace, "archive", "run_01", WorkspacePaths.DatabaseFileName);
        Assert.That(DesktopSessionService.TryResolveFromDatabaseFile(wrongParent, out _, out _), Is.False);

        string invalidSessionFolder = Path.Combine(workspace, "sessions", "bad id!", WorkspacePaths.DatabaseFileName);
        Assert.That(DesktopSessionService.TryResolveFromDatabaseFile(invalidSessionFolder, out _, out _), Is.False);

        Assert.That(DesktopSessionService.TryResolveFromDatabaseFile("   ", out _, out _), Is.False);
    }

    [Test]
    public async Task IdenticalSessionIdsAcrossDistinctWorkspacesRemainSeparateAndRefuseUnqualifiedAmbiguity()
    {
        string wsA = Path.Combine(_tempRoot, "wsA");
        string wsB = Path.Combine(_tempRoot, "wsB");
        await RecordSyntheticSessionAsync(wsA, "run1", useTimeSeries: false).ConfigureAwait(false);
        await RecordSyntheticSessionAsync(wsB, "run1", useTimeSeries: true).ConfigureAwait(false);

        SessionResolutionResult resA = SessionWorkspaceResolver.ResolveInWorkspace(wsA + Path.DirectorySeparatorChar, "run1");
        SessionResolutionResult resB = SessionWorkspaceResolver.ResolveInWorkspace(wsB + Path.DirectorySeparatorChar, "run1");

        Assert.That(resA.Kind, Is.EqualTo(SessionResolutionKind.Resolved));
        Assert.That(resB.Kind, Is.EqualTo(SessionResolutionKind.Resolved));
        Assert.That(resA.ResolvedReference!.WorkspaceRoot, Is.EqualTo(SessionReference.NormalizeWorkspaceRoot(wsA)));
        Assert.That(resB.ResolvedReference!.WorkspaceRoot, Is.EqualTo(SessionReference.NormalizeWorkspaceRoot(wsB)));
        Assert.That(resA.ResolvedReference.HasSameIdentity(resB.ResolvedReference), Is.False);

        SessionResolutionResult across = SessionWorkspaceResolver.ResolveAcrossWorkspaces("run1", [wsA, wsB]);
        Assert.That(across.Kind, Is.EqualTo(SessionResolutionKind.Ambiguous));
        Assert.That(across.ResolvedReference, Is.Null);
        Assert.That(across.Candidates.Length, Is.EqualTo(2));
        Assert.That(across.Candidates.Select(static c => c.WorkspaceRoot), Is.EquivalentTo(new[]
        {
            SessionReference.NormalizeWorkspaceRoot(wsA),
            SessionReference.NormalizeWorkspaceRoot(wsB),
        }));
    }

    [Test]
    public async Task DifferentEvidenceUnderIdenticalSessionNamesLoadsExactTargetedWorkspaceEvidence()
    {
        string wsA = Path.Combine(_tempRoot, "wsA-ev");
        string wsB = Path.Combine(_tempRoot, "wsB-ev");
        await RecordSyntheticSessionAsync(wsA, "run1", useTimeSeries: false).ConfigureAwait(false);
        await RecordSyntheticSessionAsync(wsB, "run1", useTimeSeries: true).ConfigureAwait(false);

        using var coordinator = new SessionSwitchCoordinator();
        var refA = new SessionReference(wsA, "run1");
        var refB = new SessionReference(wsB, "run1");

        var first = await coordinator.SwitchAsync(refA).ConfigureAwait(false);
        Assert.That(first.Committed, Is.True);
        Assert.That(first.ActiveSession, Is.Not.Null);
        string? digestA = first.ActiveSession!.Report.EvidenceDigest;
        string[] dtcsA = first.ActiveSession.Report.ReportedDtcs.Select(static d => d.DisplayCode).ToArray();
        Assert.That(dtcsA, Does.Contain("P0118"));
        Assert.That(dtcsA, Does.Not.Contain("P0171"));

        var second = await coordinator.SwitchAsync(refB).ConfigureAwait(false);
        Assert.That(second.Committed, Is.True);
        Assert.That(second.ActiveSession, Is.Not.Null);
        string? digestB = second.ActiveSession!.Report.EvidenceDigest;
        string[] dtcsB = second.ActiveSession.Report.ReportedDtcs.Select(static d => d.DisplayCode).ToArray();
        Assert.That(dtcsB, Does.Contain("P0171"));
        Assert.That(digestB, Is.Not.EqualTo(digestA));
        Assert.That(coordinator.ActiveReference!.WorkspaceRoot, Is.EqualTo(SessionReference.NormalizeWorkspaceRoot(wsB)));
    }

    [Test]
    public async Task SessionSwitchCoordinatorFailedOpenLeavesPreviousActiveSessionIntact()
    {
        string wsA = Path.Combine(_tempRoot, "wsA-fail");
        string missingWsB = Path.Combine(_tempRoot, "wsB-missing");
        await RecordSyntheticSessionAsync(wsA, "run1", useTimeSeries: false).ConfigureAwait(false);

        using var coordinator = new SessionSwitchCoordinator();
        var refA = new SessionReference(wsA, "run1");
        var openA = await coordinator.SwitchAsync(refA).ConfigureAwait(false);
        Assert.That(openA.Committed, Is.True);
        LoadedDiagnosticSession sessionA = coordinator.ActiveSession!;
        SessionReference activeRefA = coordinator.ActiveReference!;

        // Attempt to open missing session B via real DesktopSessionService path
        var brokenRefB = new SessionReference(missingWsB, "run-broken");
        var failedReal = await coordinator.SwitchAsync(brokenRefB).ConfigureAwait(false);
        Assert.That(failedReal.Committed, Is.False);
        Assert.That(failedReal.SupersededOrCanceled, Is.False);
        Assert.That(failedReal.Error, Is.Not.Null);
        Assert.That(coordinator.ActiveSession, Is.SameAs(sessionA));
        Assert.That(coordinator.ActiveReference, Is.EqualTo(activeRefA));

        // Attempt to open B via explicit fault hook throwing IOException
        var failedInjected = await coordinator.SwitchAsync(
            new SessionReference(wsA, "run2"),
            (_, _) => Task.FromException<LoadedDiagnosticSession>(new IOException("Simulated SQLite open failure"))).ConfigureAwait(false);
        Assert.That(failedInjected.Committed, Is.False);
        Assert.That(failedInjected.Error, Is.TypeOf<IOException>());
        Assert.That(coordinator.ActiveSession, Is.SameAs(sessionA));
        Assert.That(coordinator.ActiveReference, Is.EqualTo(activeRefA));
    }

    [Test]
    public async Task SessionSwitchCoordinatorDelayedOpenSupersededByNewerRequestIgnoresLateReturn()
    {
        string wsA = Path.Combine(_tempRoot, "wsA-delay");
        string wsB = Path.Combine(_tempRoot, "wsB-delay");
        await RecordSyntheticSessionAsync(wsA, "runA", useTimeSeries: false).ConfigureAwait(false);
        await RecordSyntheticSessionAsync(wsB, "runB", useTimeSeries: true).ConfigureAwait(false);

        LoadedDiagnosticSession realA = await DesktopSessionService.OpenSessionReadOnlyAsync(wsA, "runA", null, null).ConfigureAwait(false);
        LoadedDiagnosticSession realB = await DesktopSessionService.OpenSessionReadOnlyAsync(wsB, "runB", null, null).ConfigureAwait(false);
        var refA = new SessionReference(wsA, "runA");
        var refB = new SessionReference(wsB, "runB");

        var delayedEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelayed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool delayedObservedCancellation = false;

        using var coordinator = new SessionSwitchCoordinator();

        Task<(bool Committed, bool SupersededOrCanceled, LoadedDiagnosticSession? ActiveSession, SessionReference? ActiveReference, Exception? Error)> delayedTask =
            coordinator.SwitchAsync(refA, async (_, ct) =>
            {
                using CancellationTokenRegistration reg = ct.Register(() => delayedObservedCancellation = true);
                delayedEntered.TrySetResult();
                // Intentionally wait for manual release and return realA even though ct was cancelled!
                await releaseDelayed.Task.ConfigureAwait(false);
                return realA;
            });

        await delayedEntered.Task.ConfigureAwait(false);

        var fastResult = await coordinator.SwitchAsync(refB, (_, _) => Task.FromResult(realB)).ConfigureAwait(false);
        Assert.That(fastResult.Committed, Is.True);
        Assert.That(coordinator.ActiveSession, Is.SameAs(realB));
        Assert.That(delayedObservedCancellation, Is.True);

        // Now release the superseded slow request returning realA; it MUST NOT overwrite realB.
        releaseDelayed.TrySetResult();
        var lateOutcome = await delayedTask.ConfigureAwait(false);
        Assert.That(lateOutcome.Committed, Is.False);
        Assert.That(lateOutcome.SupersededOrCanceled, Is.True);
        Assert.That(coordinator.ActiveSession, Is.SameAs(realB));
        Assert.That(coordinator.ActiveReference!.SessionId, Is.EqualTo("runB"));
    }

    [Test]
    public async Task SessionSwitchCoordinatorConcurrentSelectionChangesCommitOnlyWinningRequest()
    {
        string wsA = Path.Combine(_tempRoot, "wsA-conc");
        string wsB = Path.Combine(_tempRoot, "wsB-conc");
        string wsC = Path.Combine(_tempRoot, "wsC-conc");
        await RecordSyntheticSessionAsync(wsA, "s1", useTimeSeries: false).ConfigureAwait(false);
        await RecordSyntheticSessionAsync(wsB, "s2", useTimeSeries: true).ConfigureAwait(false);
        await RecordSyntheticSessionAsync(wsC, "s3", useTimeSeries: false).ConfigureAwait(false);

        LoadedDiagnosticSession sess1 = await DesktopSessionService.OpenSessionReadOnlyAsync(wsA, "s1", null, null).ConfigureAwait(false);
        LoadedDiagnosticSession sess2 = await DesktopSessionService.OpenSessionReadOnlyAsync(wsB, "s2", null, null).ConfigureAwait(false);
        LoadedDiagnosticSession sess3 = await DesktopSessionService.OpenSessionReadOnlyAsync(wsC, "s3", null, null).ConfigureAwait(false);

        var ref1 = new SessionReference(wsA, "s1");
        var ref2 = new SessionReference(wsB, "s2");
        var ref3 = new SessionReference(wsC, "s3");

        var gate1Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate2Entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        int changedEvents = 0;
        using var coordinator = new SessionSwitchCoordinator();
        coordinator.ActiveSessionChanged += (_, _) => Interlocked.Increment(ref changedEvents);

        var t1 = coordinator.SwitchAsync(ref1, async (_, _) =>
        {
            gate1Entered.TrySetResult();
            await release1.Task.ConfigureAwait(false);
            return sess1;
        });
        await gate1Entered.Task.ConfigureAwait(false);

        var t2 = coordinator.SwitchAsync(ref2, async (_, _) =>
        {
            gate2Entered.TrySetResult();
            await release2.Task.ConfigureAwait(false);
            return sess2;
        });
        await gate2Entered.Task.ConfigureAwait(false);

        var t3 = coordinator.SwitchAsync(ref3, (_, _) => Task.FromResult(sess3));
        var r3 = await t3.ConfigureAwait(false);

        // Complete earlier tasks out of order after t3 committed
        release2.TrySetResult();
        release1.TrySetResult();
        var r2 = await t2.ConfigureAwait(false);
        var r1 = await t1.ConfigureAwait(false);

        Assert.That(coordinator.LatestGeneration, Is.EqualTo(3));
        Assert.That(r3.Committed, Is.True);
        Assert.That(r2.Committed, Is.False);
        Assert.That(r1.Committed, Is.False);
        Assert.That(coordinator.ActiveSession, Is.SameAs(sess3));
        Assert.That(coordinator.ActiveReference!.SessionId, Is.EqualTo("s3"));
        Assert.That(changedEvents, Is.EqualTo(1));
    }

    [Test]
    public void LocalVehicleHistoryStoreDistinctWorkspacesWithSameSessionIdNeverCollide()
    {
        string historyPath = Path.Combine(_tempRoot, "vehicle-history.json");
        var store = new LocalVehicleHistoryStore(historyPath);

        string wsA = Path.Combine(_tempRoot, "wsA-hist");
        string wsB = Path.Combine(_tempRoot, "wsB-hist");

        string entryIdA = SessionReference.CreateHistoryAssociationEntryId(wsA, "run1");
        string entryIdAWithSlash = SessionReference.CreateHistoryAssociationEntryId(wsA + Path.DirectorySeparatorChar, "run1");
        string entryIdB = SessionReference.CreateHistoryAssociationEntryId(wsB, "run1");
        string legacyId = SessionReference.CreateLegacyHistoryAssociationEntryId("run1");

        Assert.That(entryIdA, Is.EqualTo(entryIdAWithSlash));
        Assert.That(entryIdA, Is.Not.EqualTo(entryIdB));
        Assert.That(entryIdA, Is.Not.EqualTo(legacyId));
        Assert.That(entryIdB, Is.Not.EqualTo(legacyId));
        Assert.That(SessionReference.IsWorkspaceQualifiedHistoryEntryId(entryIdA, wsA, "run1"), Is.True);
        Assert.That(SessionReference.IsLegacyHistoryEntryId(legacyId, "run1"), Is.True);
        Assert.That(SessionReference.IsLegacyHistoryEntryId(entryIdA, "run1"), Is.False);

        store.Upsert(CreateHistoryEntry(entryIdA, "prof-1", "run1", wsA, "digest-a"));
        store.Upsert(CreateHistoryEntry(entryIdB, "prof-1", "run1", wsB, "digest-b"));

        IReadOnlyList<VehicleHistoryEntry> loaded = store.LoadForVehicle("prof-1");
        Assert.That(loaded, Has.Count.EqualTo(2));
        Assert.That(loaded.Select(static e => e.EntryId), Is.EquivalentTo(new[] { entryIdA, entryIdB }));
        Assert.That(loaded.Select(static e => e.WorkspaceRoot), Is.EquivalentTo(new[] { wsA, wsB }));
    }

    [Test]
    public async Task SessionComparisonSelectionStateInvalidatesImmediatelyOnSelectorOrSignalChangeAndRejectsDelayedStaleResult()
    {
        string wsA = Path.Combine(_tempRoot, "wsA-cmp");
        string wsB = Path.Combine(_tempRoot, "wsB-cmp");
        string wsC = Path.Combine(_tempRoot, "wsC-cmp");
        await RecordSyntheticSessionAsync(wsA, "run1", useTimeSeries: false).ConfigureAwait(false);
        await RecordSyntheticSessionAsync(wsB, "run1", useTimeSeries: true).ConfigureAwait(false);
        await RecordSyntheticSessionAsync(wsC, "run1", useTimeSeries: false).ConfigureAwait(false);

        LoadedDiagnosticSession sessA = await DesktopSessionService.OpenSessionReadOnlyAsync(wsA, "run1", null, null).ConfigureAwait(false);
        LoadedDiagnosticSession sessB = await DesktopSessionService.OpenSessionReadOnlyAsync(wsB, "run1", null, null).ConfigureAwait(false);

        DiagnosticSensorCatalogRow rpmA = DiagnosticSensorCatalogBuilder.Build(sessA.Report)
            .First(static r => r.SignalId == "obd.engine_speed" && r.ObservationCount > 0);
        DiagnosticSensorCatalogRow rpmB = DiagnosticSensorCatalogBuilder.Build(sessB.Report)
            .First(static r => r.SignalId == "obd.engine_speed" && r.ObservationCount > 0);

        var refA = new SessionReference(wsA, "run1");
        var refB = new SessionReference(wsB, "run1");
        var refC = new SessionReference(wsC, "run1");

        SessionComparisonResult cmp = SessionSignalComparer.Compare(
            sessA.Report,
            rpmA,
            SessionComparisonSelectionState.FormatEndpointLabel(refA),
            sessB.Report,
            rpmB,
            SessionComparisonSelectionState.FormatEndpointLabel(refB));
        Assert.That(cmp.IsComparable, Is.True);

        var state = new SessionComparisonSelectionState();
        state.UpdateSelection(refA, refB, "obd.engine_speed");
        Assert.That(state.ComparisonDisplayLabel, Does.Contain(refA.WorkspaceRoot!));
        Assert.That(state.ComparisonDisplayLabel, Does.Contain(refB.WorkspaceRoot!));
        Assert.That(state.ComparisonDisplayLabel, Does.Contain("run1"));

        Assert.That(state.TryCommitResult(cmp, refA, refB, "obd.engine_speed"), Is.True);
        Assert.That(state.HasValidCachedResult, Is.True);

        // Changing SessionA clears cached result immediately
        Assert.That(state.SetSessionA(refC), Is.True);
        Assert.That(state.HasValidCachedResult, Is.False);
        Assert.That(state.CachedResult, Is.Null);

        // Delayed result for old (refA, refB) is refused while (refC, refB) is active
        Assert.That(state.TryCommitResult(cmp, refA, refB, "obd.engine_speed"), Is.False);
        Assert.That(state.CachedResult, Is.Null);

        // Restore (refA, refB), commit, then change SessionB -> invalidated immediately
        state.SetSessionA(refA);
        Assert.That(state.TryCommitResult(cmp, refA, refB, "obd.engine_speed"), Is.True);
        Assert.That(state.SetSessionB(refC), Is.True);
        Assert.That(state.CachedResult, Is.Null);

        // Restore (refA, refB), commit, then change SignalId -> invalidated immediately
        state.SetSessionB(refB);
        Assert.That(state.TryCommitResult(cmp, refA, refB, "obd.engine_speed"), Is.True);
        Assert.That(state.SetSignalId("obd.coolant_temp"), Is.True);
        Assert.That(state.CachedResult, Is.Null);
    }

    [Test]
    public async Task SessionWorkspaceResolverRefusesLegacyAmbiguousReferenceWithCandidatesList()
    {
        string wsA = Path.Combine(_tempRoot, "wsA-leg");
        string wsB = Path.Combine(_tempRoot, "wsB-leg");
        await RecordSyntheticSessionAsync(wsA, "run1", useTimeSeries: false).ConfigureAwait(false);
        await RecordSyntheticSessionAsync(wsB, "run1", useTimeSeries: true).ConfigureAwait(false);

        SessionReference legacyRef = SessionReference.CreateLegacyAmbiguous("run1");
        Assert.That(legacyRef.WorkspaceRoot, Is.Null);
        Assert.That(legacyRef.IsLegacyAmbiguous, Is.True);

        SessionResolutionResult resMulti = SessionWorkspaceResolver.Resolve(legacyRef, candidateWorkspaceRoots: [wsA, wsB]);
        Assert.That(resMulti.Kind, Is.EqualTo(SessionResolutionKind.Ambiguous));
        Assert.That(resMulti.ResolvedReference, Is.Null);
        Assert.That(resMulti.Candidates.Length, Is.EqualTo(2));

        // Even with a single matching workspace, a legacy entry lacking WorkspaceRoot refuses silent fallback.
        SessionResolutionResult resSingle = SessionWorkspaceResolver.Resolve(legacyRef, candidateWorkspaceRoots: [wsA]);
        Assert.That(resSingle.Kind, Is.EqualTo(SessionResolutionKind.Ambiguous));
        Assert.That(resSingle.ResolvedReference, Is.Null);
        Assert.That(resSingle.Candidates.Length, Is.EqualTo(1));

        VehicleHistoryEntry legacyHistory = CreateHistoryEntry("sess-run1", "prof-1", "run1", workspaceRoot: null, digest: null);
        SessionResolutionResult resHist = SessionWorkspaceResolver.ResolveHistoryEntry(legacyHistory, candidateWorkspaceRoots: [wsA, wsB]);
        Assert.That(resHist.Kind, Is.EqualTo(SessionResolutionKind.Ambiguous));
        Assert.That(resHist.Candidates.Length, Is.EqualTo(2));
    }

    [Test]
    public async Task SessionWorkspaceResolverReturnsWorkspaceMissingWhenTargetDirectoryIsAbsent()
    {
        string wsA = Path.Combine(_tempRoot, "wsA-present");
        string missingWs = Path.Combine(_tempRoot, "ws-deleted");
        await RecordSyntheticSessionAsync(wsA, "run1", useTimeSeries: false).ConfigureAwait(false);

        // Must return WorkspaceMissing and NEVER fall back to wsA even though wsA has "run1"
        var missingRef = new SessionReference(missingWs, "run1");
        SessionResolutionResult res = SessionWorkspaceResolver.Resolve(missingRef, candidateWorkspaceRoots: [wsA]);
        Assert.That(res.Kind, Is.EqualTo(SessionResolutionKind.WorkspaceMissing));
        Assert.That(res.ResolvedReference, Is.Null);

        // Existing workspace without that session returns NotFound (not WorkspaceMissing, and never falls back to wsA)
        string emptyWs = Path.Combine(_tempRoot, "ws-empty");
        Directory.CreateDirectory(emptyWs);
        SessionResolutionResult notFound = SessionWorkspaceResolver.Resolve(new SessionReference(emptyWs, "run1"), candidateWorkspaceRoots: [wsA]);
        Assert.That(notFound.Kind, Is.EqualTo(SessionResolutionKind.NotFound));
        Assert.That(notFound.ResolvedReference, Is.Null);
    }

    [Test]
    public async Task RecurrenceBatchRunnerDeduplicatesByWorkspaceAndSessionIdAndPreservesAllSkippedWarnings()
    {
        string wsA = Path.Combine(_tempRoot, "wsA-rec");
        string wsB = Path.Combine(_tempRoot, "wsB-rec");
        string missingWs = Path.Combine(_tempRoot, "ws-missing-rec");

        await RecordSyntheticSessionAsync(wsA, "run1", useTimeSeries: false).ConfigureAwait(false);
        await RecordSyntheticSessionAsync(wsB, "run1", useTimeSeries: true).ConfigureAwait(false);

        var entries = new List<VehicleHistoryEntry>
        {
            CreateHistoryEntry(
                SessionReference.CreateHistoryAssociationEntryId(wsA, "run1"),
                "prof-rec",
                "run1",
                wsA,
                digest: null,
                recordedUtc: "2026-01-01 10:00:00 UTC"),
            // Duplicate of (wsA, run1) should be deduplicated
            CreateHistoryEntry(
                "dup-wsA-run1",
                "prof-rec",
                "run1",
                wsA + Path.DirectorySeparatorChar,
                digest: null,
                recordedUtc: "2026-01-01 10:05:00 UTC"),
            // Same SessionId "run1" in wsB MUST NOT be collapsed with wsA/run1
            CreateHistoryEntry(
                SessionReference.CreateHistoryAssociationEntryId(wsB, "run1"),
                "prof-rec",
                "run1",
                wsB,
                digest: null,
                recordedUtc: "2026-01-02 10:00:00 UTC"),
            // Failure 1: missing workspace
            CreateHistoryEntry(
                SessionReference.CreateHistoryAssociationEntryId(missingWs, "bad1"),
                "prof-rec",
                "bad1",
                missingWs,
                digest: null,
                recordedUtc: "2026-01-03 10:00:00 UTC"),
            // Failure 2: existing workspace, missing session DB
            CreateHistoryEntry(
                SessionReference.CreateHistoryAssociationEntryId(wsA, "bad2"),
                "prof-rec",
                "bad2",
                wsA,
                digest: null,
                recordedUtc: "2026-01-04 10:00:00 UTC"),
            // Failure 3: legacy entry missing WorkspaceRoot
            CreateHistoryEntry(
                "sess-legacy1",
                "prof-rec",
                "legacy1",
                workspaceRoot: null,
                digest: null,
                recordedUtc: "2026-01-05 10:00:00 UTC"),
        };

        RecurrenceBatchResult result = await RecurrenceBatchRunner
            .RunAsync(entries, VehicleApplicabilityProfile.Unknown)
            .ConfigureAwait(false);

        Assert.That(result.LoadedSessionCount, Is.EqualTo(2));
        Assert.That(result.TotalDistinctSessionCount, Is.EqualTo(4)); // wsA/run1, wsB/run1, missingWs/bad1, wsA/bad2
        Assert.That(result.AnalyzedSessions.Length, Is.EqualTo(2));
        Assert.That(result.AnalyzedSessions[0].WorkspaceRoot, Is.EqualTo(SessionReference.NormalizeWorkspaceRoot(wsA)));
        Assert.That(result.AnalyzedSessions[1].WorkspaceRoot, Is.EqualTo(SessionReference.NormalizeWorkspaceRoot(wsB)));

        Assert.That(result.HasWarnings, Is.True);
        Assert.That(result.SkippedWarnings.Length, Is.EqualTo(3));
        Assert.That(result.SkippedWarnings[0], Does.Contain("bad1"));
        Assert.That(result.SkippedWarnings[1], Does.Contain("bad2"));
        Assert.That(result.SkippedWarnings[2], Does.Contain("legacy1"));
        Assert.That(result.Summaries.Length, Is.GreaterThan(0));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [Category("Slow")]
    public void MainWindowStaOpenSessionFailurePreservesActiveSessionSelectorWorkspaceAndReport()
    {
        RunStaWpfTest(async () =>
        {
            string wsA = Path.Combine(_tempRoot, "ui-wsA");
            string wsMissing = Path.Combine(_tempRoot, "ui-wsMissing");
            await RecordSyntheticSessionAsync(wsA, "runA", useTimeSeries: false).ConfigureAwait(true);

            // Create a corrupt session DB inside wsA so it appears in SessionSelector and fails on open.
            string corruptDir = Path.Combine(wsA, "sessions", "runCorrupt");
            Directory.CreateDirectory(corruptDir);
            await File.WriteAllTextAsync(Path.Combine(corruptDir, WorkspacePaths.DatabaseFileName), "not-a-sqlite-file").ConfigureAwait(true);

            var historyStore = new LocalVehicleHistoryStore(Path.Combine(_tempRoot, "history-fail.json"));
            var errors = new List<(string Title, string Message)>();
            TaskCompletionSource? nextErrorTcs = null;
            using var window = CreateHiddenTestWindow(historyStore, errors, () => nextErrorTcs?.TrySetResult());
            try
            {
                window.Show();

                await window.OpenSessionAsync(wsA, "runA").ConfigureAwait(true);
                Assert.That(errors, Is.Empty);
                Assert.That(window.LoadedSession, Is.Not.Null);
                Assert.That(window.ActiveWorkspace, Is.EqualTo(SessionReference.NormalizeWorkspaceRoot(wsA)));
                Assert.That(window.CurrentReport.SessionId, Is.EqualTo("runA"));

                var selector = (ComboBox)window.FindName("SessionSelector");
                Assert.That(selector.SelectedItem, Is.InstanceOf<SessionReference>());
                Assert.That(((SessionReference)selector.SelectedItem!).SessionId, Is.EqualTo("runA"));

                // 1. Selecting corrupt session in SessionSelector fails and reverts selector back to runA.
                nextErrorTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                SessionReference corruptRef = ((IReadOnlyList<SessionReference>)selector.ItemsSource).First(static r => r.SessionId == "runCorrupt");
                selector.SelectedItem = corruptRef;
                await nextErrorTcs.Task.ConfigureAwait(true);

                Assert.That(window.CurrentReport.SessionId, Is.EqualTo("runA"));
                Assert.That(window.ActiveWorkspace, Is.EqualTo(SessionReference.NormalizeWorkspaceRoot(wsA)));
                Assert.That(((SessionReference)selector.SelectedItem!).SessionId, Is.EqualTo("runA"));

                // 2. Attempting to open missing workspace leaves runA intact too.
                await window.OpenSessionAsync(wsMissing, "runB").ConfigureAwait(true);
                Assert.That(errors, Has.Count.EqualTo(2));
                Assert.That(window.CurrentReport.SessionId, Is.EqualTo("runA"));
                Assert.That(window.ActiveWorkspace, Is.EqualTo(SessionReference.NormalizeWorkspaceRoot(wsA)));
                Assert.That(((SessionReference)selector.SelectedItem!).SessionId, Is.EqualTo("runA"));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [Category("Slow")]
    public void MainWindowStaDuplicateRun1AcrossTwoWorkspacesStayDistinctInHistoryAndCompareAndClearOnChange()
    {
        RunStaWpfTest(async () =>
        {
            string wsA = Path.Combine(_tempRoot, "ui-cmp-wsA");
            string wsB = Path.Combine(_tempRoot, "ui-cmp-wsB");
            await RecordSyntheticSessionAsync(wsA, "run1", useTimeSeries: false).ConfigureAwait(true);
            await RecordSyntheticSessionAsync(wsB, "run1", useTimeSeries: true).ConfigureAwait(true);

            var historyStore = new LocalVehicleHistoryStore(Path.Combine(_tempRoot, "history-cmp.json"));
            var errors = new List<(string Title, string Message)>();
            using var window = CreateHiddenTestWindow(historyStore, errors);
            try
            {
                window.Show();

                await window.OpenSessionAsync(wsA, "run1").ConfigureAwait(true);
                window.AssociateCurrentSessionWithVehicleHistory();

                await window.OpenSessionAsync(wsB, "run1").ConfigureAwait(true);
                window.AssociateCurrentSessionWithVehicleHistory();
                Assert.That(errors, Is.Empty);

                var historyGrid = (DataGrid)window.FindName("VehicleHistoryGrid");
                var historyRows = (IReadOnlyList<VehicleHistoryGridRow>)historyGrid.ItemsSource;
                Assert.That(historyRows, Has.Count.EqualTo(2));
                Assert.That(historyRows.Select(static r => r.WorkspaceRoot), Is.EquivalentTo(new[]
                {
                    SessionReference.NormalizeWorkspaceRoot(wsA),
                    SessionReference.NormalizeWorkspaceRoot(wsB),
                }));

                var compareA = (ComboBox)window.FindName("CompareSessionASelector");
                var compareB = (ComboBox)window.FindName("CompareSessionBSelector");
                var signalSelector = (ComboBox)window.FindName("CompareSessionsSignalSelector");
                var banner = (TextBlock)window.FindName("SessionCompareBannerText");
                var statsGrid = (DataGrid)window.FindName("SessionCompareStatsGrid");
                var chart = (OpenVehicleLab.Desktop.Controls.Charts.TelemetryChartControl)window.FindName("SessionCompareChart");

                var compareItems = (IReadOnlyList<SessionReference>)compareA.ItemsSource;
                Assert.That(compareItems, Has.Count.EqualTo(2));
                SessionReference itemWsA = compareItems.Single(r => string.Equals(r.WorkspaceRoot, SessionReference.NormalizeWorkspaceRoot(wsA), SessionReference.PathComparison));
                SessionReference itemWsB = compareItems.Single(r => string.Equals(r.WorkspaceRoot, SessionReference.NormalizeWorkspaceRoot(wsB), SessionReference.PathComparison));
                Assert.That(itemWsA.EffectiveDisplayLabel, Is.Not.EqualTo(itemWsB.EffectiveDisplayLabel));

                compareA.SelectedItem = itemWsA;
                compareB.SelectedItem = itemWsB;
                signalSelector.SelectedItem = "obd.engine_speed";

                await window.RunSessionCompareAsync().ConfigureAwait(true);
                Assert.That(errors, Is.Empty);
                Assert.That(banner.Text, Does.Contain(SessionReference.NormalizeWorkspaceRoot(wsA)));
                Assert.That(banner.Text, Does.Contain(SessionReference.NormalizeWorkspaceRoot(wsB)));
                Assert.That(banner.Text, Does.Contain("run1"));
                Assert.That(statsGrid.Items.Count, Is.GreaterThan(0));
                Assert.That(window.ComparisonSelectionState.HasValidCachedResult, Is.True);

                // Changing SessionA immediately clears stats, chart, and cached result.
                compareA.SelectedItem = itemWsB;
                Assert.That(window.ComparisonSelectionState.HasValidCachedResult, Is.False);
                Assert.That(statsGrid.Items.Count, Is.EqualTo(0));
                Assert.That(chart.DualProjection, Is.Null);

                // Re-run comparison then change Signal selector -> immediately clears.
                compareA.SelectedItem = itemWsA;
                await window.RunSessionCompareAsync().ConfigureAwait(true);
                Assert.That(window.ComparisonSelectionState.HasValidCachedResult, Is.True);
                Assert.That(statsGrid.Items.Count, Is.GreaterThan(0));

                string? otherSignal = ((IEnumerable<string>)signalSelector.ItemsSource)
                    .FirstOrDefault(static s => s != "obd.engine_speed");
                Assert.That(otherSignal, Is.Not.Null);
                signalSelector.SelectedItem = otherSignal;
                Assert.That(window.ComparisonSelectionState.HasValidCachedResult, Is.False);
                Assert.That(statsGrid.Items.Count, Is.EqualTo(0));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void MainWindowStaOpenWorkspacePopulatesSessionOvlSqliteAndRefusesLegacyAmbiguousHistoryAndLabelsManualDtcs()
    {
        RunStaWpfTest(async () =>
        {
            string ws = Path.Combine(_tempRoot, "ui-fa1-ws");
            await RecordSyntheticSessionAsync(ws, "alpha", useTimeSeries: false).ConfigureAwait(true);

            string legacyDecoyDir = Path.Combine(ws, "sessions", "old-decoy");
            Directory.CreateDirectory(legacyDecoyDir);
            await File.WriteAllTextAsync(Path.Combine(legacyDecoyDir, "session.sqlite"), "decoy").ConfigureAwait(true);

            var historyStore = new LocalVehicleHistoryStore(Path.Combine(_tempRoot, "history-legacy.json"));
            historyStore.Upsert(CreateHistoryEntry("sess-alpha", VehicleApplicabilityProfile.Unknown.ProfileId, "alpha", workspaceRoot: null, digest: null));
            historyStore.Upsert(CreateHistoryEntry("sess-missing", VehicleApplicabilityProfile.Unknown.ProfileId, "missing-run", workspaceRoot: Path.Combine(_tempRoot, "missing-ws"), digest: null));

            var errors = new List<(string Title, string Message)>();
            using var window = CreateHiddenTestWindow(historyStore, errors);
            try
            {
                window.Show();

                await window.OpenWorkspaceAsync(ws).ConfigureAwait(true);
                Assert.That(errors, Is.Empty);

                var selector = (ComboBox)window.FindName("SessionSelector");
                var selectorRefs = (IReadOnlyList<SessionReference>)selector.ItemsSource;
                Assert.That(selectorRefs.Select(static r => r.SessionId), Is.EqualTo(ExpectedAlphaSessionId));

                // Legacy entry in Compare selector is explicitly tagged and refused on Compare.
                var compareA = (ComboBox)window.FindName("CompareSessionASelector");
                var compareB = (ComboBox)window.FindName("CompareSessionBSelector");
                SessionReference legacyItem = ((IReadOnlyList<SessionReference>)compareA.ItemsSource)
                    .Single(static r => r.IsLegacyAmbiguous && r.SessionId == "alpha");
                Assert.That(legacyItem.EffectiveDisplayLabel, Does.Contain("[AMBIGUOUS legacy]"));

                compareA.SelectedItem = legacyItem;
                compareB.SelectedItem = selectorRefs[0];
                await window.RunSessionCompareAsync().ConfigureAwait(true);
                Assert.That(errors, Has.Count.EqualTo(1));
                Assert.That(errors[0].Title, Does.Contain("Resolve Session A"));

                // Recurrence preserves warnings cleanly on FooterStatusText.
                RecurrenceBatchResult batch = await window.AnalyzeFaultRecurrenceAsync().ConfigureAwait(true);
                Assert.That(batch.SkippedWarnings.Length, Is.EqualTo(2));
                var footer = (TextBlock)window.FindName("FooterStatusText");
                Assert.That(footer.Text, Does.Contain("alpha"));
                Assert.That(footer.Text, Does.Contain("missing-run"));

                // Manual DTC overlay remains clearly labeled as Manual / Pasted when switching sessions.
                var manualBox = (TextBox)window.FindName("ManualDtcInput");
                manualBox.Text = "P0420";
                await window.SubmitManualDtcAsync().ConfigureAwait(true);

                var faultGrid = (DataGrid)window.FindName("FaultCodesGrid");
                var faultRows = (IReadOnlyList<FaultCodeRow>)faultGrid.ItemsSource;
                FaultCodeRow manualRow = faultRows.Single(static r => r.DisplayCode == "P0420");
                Assert.That(manualRow.SourceEcu, Does.Contain("Manual / Pasted"));

                var banner = (TextBlock)window.FindName("SessionBannerText");
                Assert.That(banner.Text, Does.Contain("Manual/Pasted Overlay"));

                // Regression (F-W4-7): cross-workspace sessions sharing identical SessionId ('run1') report 2 occurrences of 2.
                DiagnosticInvestigationReport baseReport = OfflineDiagnosticInvestigator.Investigate(
                    VehicleApplicabilityProfile.Unknown,
                    ["P0171"],
                    null);
                DiagnosticInvestigationReport reportA = baseReport with { SessionId = "run1" };
                DiagnosticInvestigationReport reportB = baseReport with { SessionId = "run1" };
                System.Collections.Immutable.ImmutableArray<FaultRecurrenceSummary> recurrence = FaultRecurrenceAnalyzer.Analyze(
                    [(reportA, "2026-01-01 00:00:00 UTC", true), (reportB, "2026-01-02 00:00:00 UTC", true)],
                    []);
                Assert.That(recurrence.Length, Is.EqualTo(1));
                Assert.That(recurrence[0].OccurrenceCount, Is.EqualTo(2));
                Assert.That(recurrence[0].TotalSessionsEvaluated, Is.EqualTo(2));
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static MainWindow CreateHiddenTestWindow(
        LocalVehicleHistoryStore historyStore,
        List<(string Title, string Message)> capturedErrors,
        Action? onError = null) =>
        new(
            initialWorkspace: null,
            initialSessionId: null,
            loadDemoOnStartup: false,
            loadEnhancedDemoOnStartup: false,
            historyStore: historyStore)
        {
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Width = 1020,
            Height = 680,
            WarningPresenter = (title, message) =>
            {
                capturedErrors.Add((title, message));
                onError?.Invoke();
            },
        };

    private static void RunStaWpfTest(Func<Task> testBody)
    {
        EnsureWpfApplicationInitialized();
        Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        var frame = new DispatcherFrame();
        Exception? captured = null;

        async Task ExecuteAsync()
        {
            try
            {
                await testBody().ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                captured = ex;
            }
            finally
            {
                frame.Continue = false;
            }
        }

        try
        {
            _ = ExecuteAsync();
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }

        if (captured is not null)
        {
            ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    private static void EnsureWpfApplicationInitialized()
    {
        lock (WpfAppLock)
        {
            if (Application.Current is not null)
            {
                return;
            }

            using var ready = new ManualResetEventSlim(false);
            Exception? startupError = null;
            var appThread = new Thread(() =>
            {
                try
                {
                    if (Application.Current is null)
                    {
                        var app = new Application
                        {
                            ShutdownMode = ShutdownMode.OnExplicitShutdown,
                        };
                        app.Resources.MergedDictionaries.Add(new ResourceDictionary
                        {
                            Source = new Uri("/OpenVehicleLab.Desktop;component/Workbench.xaml", UriKind.Relative),
                        });
                    }

                    ready.Set();
                    Dispatcher.Run();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    startupError = ex;
                    ready.Set();
                }
            })
            {
                IsBackground = true,
                Name = "OVL-D4-WpfAppHost",
            };
            appThread.SetApartmentState(ApartmentState.STA);
            appThread.Start();
            ready.Wait();
            if (startupError is not null)
            {
                ExceptionDispatchInfo.Capture(startupError).Throw();
            }
        }
    }

    private static async Task RecordSyntheticSessionAsync(string workspaceRoot, string sessionId, bool useTimeSeries)
    {
        Directory.CreateDirectory(workspaceRoot);
        var store = new SqliteSessionStore(workspaceRoot);
        await using OpenVehicleLab.Core.Acquisition.IObservationSource source = useTimeSeries
            ? new SyntheticObdTimeSeriesSource()
            : new SyntheticObdDiagnosticSource();
        RecordingResult recording = await RecordingCoordinator
            .RecordAsync(source, store, RecordingOptions.Default, sessionId)
            .ConfigureAwait(false);
        Assert.That(recording.FinalizationConfirmed, Is.True, recording.FailureDetail);
    }

    private static VehicleHistoryEntry CreateHistoryEntry(
        string entryId,
        string profileId,
        string sessionId,
        string? workspaceRoot,
        string? digest,
        string? recordedUtc = null) =>
        new(
            EntryId: entryId,
            FormatVersion: VehicleHistoryEntry.SupportedFormatVersion,
            VehicleProfileId: profileId,
            VehicleSummary: "Synthetic Vehicle",
            EntryKind: VehicleHistoryEntryKind.DiagnosticRecording,
            EntrySource: "SQLite Session",
            RecordedTimestampUtc: recordedUtc ?? "2026-01-01 00:00:00 UTC",
            UserEventDate: null,
            Title: $"Session '{sessionId}'",
            Notes: string.Empty,
            SessionId: sessionId,
            WorkspaceRoot: workspaceRoot,
            EvidenceDigest: digest,
            ReferenceCategory: ReferenceRecordingCategory.None,
            ReferenceTier: ReferenceValidationTier.UserDesignated,
            OperatingConditions: null,
            AssociatedDtcs: ImmutableArray<string>.Empty,
            CreatedUtc: "2026-01-01 00:00:00 UTC");
}
