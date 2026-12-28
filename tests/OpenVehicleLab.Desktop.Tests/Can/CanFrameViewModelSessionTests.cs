using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Tests.Can;

/// <summary>SB07 fix rows 7.1 (follow session switches), 7.2 (detail panel state) and 7.3 (no synchronous work on the caller).</summary>
[TestFixture]
public sealed class CanFrameViewModelSessionTests
{
    private string _root = string.Empty;
    private string _sessionId = string.Empty;
    private CanFrameProjection _real = null!;

    [SetUp]
    public async Task RecordSyntheticSession()
    {
        _root = Path.Combine(Path.GetTempPath(), $"ovl-sb07-sw-{Guid.NewGuid():N}");
        _sessionId = await DesktopSessionService.RecordSyntheticCanSessionAsync(_root);
        _real = await DesktopSessionService.OpenCanFramesReadOnlyAsync(_root, _sessionId);
    }

    [TearDown]
    public void RemoveWorkspace()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    // ---- 7.1 ----

    [Test]
    public async Task SwitchWhileLoadingClearsAtOnceCancelsTheOldLoadAndDiscardsItsLateResult()
    {
        var gate = new TaskCompletionSource<CanFrameProjection>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tokens = new List<CancellationToken>();
        var requested = new List<(string Workspace, string Session)>();
        using var model = new CanFrameViewModel((ws, sid, ct) =>
        {
            lock (tokens)
            {
                tokens.Add(ct);
                requested.Add((ws, sid));
            }

            return sid == "slow-a" ? gate.Task : Task.FromResult(_real);
        });
        Assert.That(await model.SetActiveSessionAsync(_root, _sessionId, visible: true), Is.True);
        Assert.That(model.Page, Is.Not.Empty);

        Task<bool> slow = model.SetActiveSessionAsync(_root, "slow-a", visible: true);
        Assert.That(model.Page, Is.Empty, "the old session's rows must not stay on screen while the new one loads");
        Assert.That(model.LoadedSessionId, Is.Null);
        await WaitUntilAsync(() => { lock (tokens) { return tokens.Count == 2; } });

        Task<bool> next = model.SetActiveSessionAsync(_root, "next-b", visible: true);
        Assert.That(tokens[1].IsCancellationRequested, Is.True);
        Assert.That(await next, Is.True);

        gate.SetResult(_real);
        Assert.That(await slow, Is.False, "the late result of the superseded load is discarded");
        Assert.That(requested[^1].Session, Is.EqualTo("next-b"));
        Assert.That(model.LoadedSessionKey, Is.EqualTo((_root, "next-b")));
    }

    [Test]
    public async Task SwitchWhileHiddenClearsButDoesNotLoadUntilVisible()
    {
        var calls = new List<string>();
        using var model = new CanFrameViewModel((_, sid, _) =>
        {
            lock (calls)
            {
                calls.Add(sid);
            }

            return Task.FromResult(_real);
        });
        await model.SetActiveSessionAsync(_root, "one", visible: true);
        Assert.That(model.Page, Is.Not.Empty);

        Assert.That(await model.SetActiveSessionAsync(_root, "two", visible: false), Is.False);

        Assert.That(model.Page, Is.Empty);
        Assert.That(model.Keys, Is.Empty);
        Assert.That(model.Detail, Is.Null);
        Assert.That(string.Join(",", calls), Is.EqualTo("one"), "nothing is read while the view is hidden");

        Assert.That(await model.SetActiveSessionAsync(_root, "two", visible: true), Is.True);
        Assert.That(string.Join(",", calls), Is.EqualTo("one,two"));
        Assert.That(model.LoadedSessionKey, Is.EqualTo((_root, "two")));
    }

    [Test]
    public async Task SameSessionIdInAnotherWorkspaceIsADifferentSession()
    {
        string otherRoot = Path.Combine(Path.GetTempPath(), $"ovl-sb07-other-{Guid.NewGuid():N}");
        var calls = new List<(string Workspace, string Session)>();
        using var model = new CanFrameViewModel((ws, sid, _) =>
        {
            lock (calls)
            {
                calls.Add((ws, sid));
            }

            return Task.FromResult(_real);
        });
        await model.SetActiveSessionAsync(_root, "shared-id", visible: true);

        Assert.That(await model.SetActiveSessionAsync(otherRoot, "shared-id", visible: false), Is.False);
        Assert.That(model.Page, Is.Empty, "same ID, different workspace: the view is cleared");

        Assert.That(await model.SetActiveSessionAsync(otherRoot, "shared-id", visible: true), Is.True);
        Assert.That(calls, Is.EqualTo(new[] { (_root, "shared-id"), (otherRoot, "shared-id") }));
        Assert.That(model.LoadedSessionKey, Is.EqualTo((otherRoot, "shared-id")));
    }

    [Test]
    public async Task ReannouncingTheSameActiveSessionKeepsTheLoadedData()
    {
        int calls = 0;
        using var model = new CanFrameViewModel((_, _, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult(_real);
        });
        await model.SetActiveSessionAsync(_root, _sessionId, visible: true);

        Assert.That(await model.SetActiveSessionAsync(_root, _sessionId, visible: true), Is.False);

        Assert.That(calls, Is.EqualTo(1));
        Assert.That(model.Page, Is.Not.Empty);
    }

    [Test]
    public async Task ClearingTheActiveSessionEmptiesTheView()
    {
        using var model = new CanFrameViewModel((_, _, _) => Task.FromResult(_real));
        await model.SetActiveSessionAsync(_root, _sessionId, visible: true);

        await model.SetActiveSessionAsync(null, null, visible: true);

        Assert.That(model.Page, Is.Empty);
        Assert.That(model.LoadedSessionKey, Is.Null);
    }

    // ---- 7.2 ----

    [Test]
    public async Task DetailShowsRawEnvelopeHexOfAnInvalidEnvelopeRow()
    {
        using var model = new CanFrameViewModel((_, _, _) => Task.FromResult(_real));
        await model.LoadAsync(_root, _sessionId);
        CanFrameRow invalid = _real.Rows.Single(r => r.Validity == CanFrameValidity.InvalidEnvelope);

        Assert.That(model.GoToAppendIndex(invalid.AppendIndex), Is.True);
        Assert.That(model.SelectAppendIndex(invalid.AppendIndex), Is.True);

        CanFrameDetail detail = model.Detail!;
        Assert.That(detail.AppendIndex, Is.EqualTo(invalid.AppendIndex));
        Assert.That(detail.SessionId, Is.EqualTo(_sessionId));
        Assert.That(detail.Segment, Is.EqualTo("1"));
        Assert.That(detail.Ticks, Is.EqualTo("31000"));
        Assert.That(detail.SourceSequence, Is.EqualTo(invalid.SourceSequence!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(detail.Format, Is.EqualTo("ovl.can.raw.v1"));
        Assert.That(detail.RawEnvelopeHex, Is.EqualTo("4F 56 4C"));
        Assert.That(detail.Validity, Does.StartWith("Invalid envelope"));
    }

    [Test]
    public async Task DetailOfTheRowAfterAnEvidenceRecordUsesItsRealAppendIndex()
    {
        using var model = new CanFrameViewModel((_, _, _) => Task.FromResult(_real));
        await model.LoadAsync(_root, _sessionId);
        long evidenceIndex = _real.Summary.EvidenceRecordAppendIndices.Single();

        Assert.That(model.TryGoToAppendIndex((evidenceIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), out string message), Is.True, message);

        CanFrameDetail detail = model.Detail!;
        Assert.That(detail.AppendIndex, Is.EqualTo(evidenceIndex + 1));
        Assert.That(detail.Validity, Is.EqualTo("Valid"));
        Assert.That(detail.RawEnvelopeHex, Does.StartWith("4F 56 4C"), "magic bytes of the stored envelope");
        Assert.That(model.Page.Any(r => r.AppendIndex == evidenceIndex + 1), Is.True, "the page containing the row is shown");
    }

    [Test]
    public async Task GoToRejectsEvidenceRecordsUnknownIndicesAndNonNumbersWithAReason()
    {
        using var model = new CanFrameViewModel((_, _, _) => Task.FromResult(_real));
        await model.LoadAsync(_root, _sessionId);
        long evidenceIndex = _real.Summary.EvidenceRecordAppendIndices.Single();
        long before = model.Detail?.AppendIndex ?? -1;

        Assert.That(model.TryGoToAppendIndex(evidenceIndex.ToString(System.Globalization.CultureInfo.InvariantCulture), out string evidenceMessage), Is.False);
        Assert.That(evidenceMessage, Does.Contain("evidence record"));
        Assert.That(model.TryGoToAppendIndex("99999999", out string missing), Is.False);
        Assert.That(missing, Does.Contain("not a retained frame row"));
        Assert.That(model.TryGoToAppendIndex("abc", out string bad), Is.False);
        Assert.That(bad, Does.Contain("whole number"));
        Assert.That(model.Detail?.AppendIndex ?? -1, Is.EqualTo(before));
    }

    [Test]
    public async Task DetailIsClearedWhenTheLoadedSessionChanges()
    {
        using var model = new CanFrameViewModel((_, _, _) => Task.FromResult(_real));
        await model.LoadAsync(_root, _sessionId);
        model.SelectAppendIndex(_real.Rows[0].AppendIndex);
        Assert.That(model.Detail, Is.Not.Null);

        await model.SetActiveSessionAsync(_root, "another", visible: false);

        Assert.That(model.Detail, Is.Null);
    }

    // ---- 7.3 ----

    [Test]
    public async Task OpenerThatBlocksSynchronouslyDoesNotBlockTheCaller()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int callerThread = Environment.CurrentManagedThreadId;
        int openerThread = -1;
        using var model = new CanFrameViewModel((_, _, _) =>
        {
            openerThread = Environment.CurrentManagedThreadId;
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10), CancellationToken.None);
            return Task.FromResult(_real);
        });

        Task<bool> load = model.LoadAsync(_root, _sessionId);
        bool callerReturned = !load.IsCompleted;
        Assert.That(entered.Wait(TimeSpan.FromSeconds(10)), Is.True);
        release.Set();

        Assert.That(callerReturned, Is.True, "LoadAsync returns while the opener is still blocked");
        Assert.That(openerThread, Is.Not.EqualTo(callerThread), "the opener runs on a worker thread");
        Assert.That(await load, Is.True);
    }

    [Test]
    public async Task DemoRecordingRunsOffTheCallerThreadThenLoadsTheRecordedSession()
    {
        int callerThread = Environment.CurrentManagedThreadId;
        int recorderThread = -1;
        var opened = new List<string>();
        using var model = new CanFrameViewModel(
            (_, sid, _) =>
            {
                lock (opened)
                {
                    opened.Add(sid);
                }

                return Task.FromResult(_real);
            },
            (_, _) =>
            {
                recorderThread = Environment.CurrentManagedThreadId;
                Thread.Sleep(50);
                return Task.FromResult("demo-can-test");
            });

        Task<bool> recording = model.RecordDemoAndLoadAsync(_root);

        Assert.That(await recording, Is.True);
        Assert.That(recorderThread, Is.Not.EqualTo(callerThread));
        Assert.That(string.Join(",", opened), Is.EqualTo("demo-can-test"));
        Assert.That(model.LoadedSessionKey, Is.EqualTo((_root, "demo-can-test")));
    }

    [Test]
    public async Task DemoRecordingResultIsDiscardedWhenTheActiveSessionSwitchesMeanwhile()
    {
        using var inRecorder = new ManualResetEventSlim();
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken recorderToken = default;
        using var model = new CanFrameViewModel(
            (_, _, _) => Task.FromResult(_real),
            (_, ct) =>
            {
                recorderToken = ct;
                inRecorder.Set();
                return gate.Task;
            });

        Task<bool> recording = model.RecordDemoAndLoadAsync(_root);
        Assert.That(inRecorder.Wait(TimeSpan.FromSeconds(10)), Is.True);
        await model.SetActiveSessionAsync(_root, "switched", visible: false);
        Assert.That(recorderToken.IsCancellationRequested, Is.True);

        gate.SetResult("demo-can-late");
        Assert.That(await recording, Is.False);
        Assert.That(model.LoadedSessionKey, Is.Null);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "condition not reached");
            await Task.Delay(5);
        }
    }
}
