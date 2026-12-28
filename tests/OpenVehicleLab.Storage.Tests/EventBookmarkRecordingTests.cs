using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>Moments marked during a recording. A scripted adapter; nothing is opened.</summary>
[TestFixture]
public sealed class EventBookmarkRecordingTests
{
    private static readonly string[] CodeMarks = ["P0171 Stored", "P0171 Pending"];
    private static readonly string?[] LampMarks = ["on", "off"];

    [Test]
    public async Task AMarkPressedWhileRecordingIsSavedAndReplayedTheSameEveryTime()
    {
        bool? beforeRecording = null;
        (DiagnosticInvestigationReport report, DiagnosticInvestigationReport again, long observations) = await RecordAsync(
            "marks-01",
            static (source, call) =>
            {
                if (call == 2)
                {
                    Assert.That(source.MarkEvent(EventBookmarkKind.StumbleOrHesitation, "once\r\nmore"), Is.True);
                }
            },
            before: source => beforeRecording = source.MarkEvent(EventBookmarkKind.ManualMark),
            after: source => Assert.That(source.MarkEvent(EventBookmarkKind.ManualMark), Is.False));
        (DiagnosticInvestigationReport plain, _, long plainObservations) = await RecordAsync("marks-02", static (_, _) => { });

        SessionEventBookmark mark = report.Bookmarks.Single(static b => b.Kind == EventBookmarkKind.StumbleOrHesitation);
        Assert.Multiple(() =>
        {
            Assert.That(beforeRecording, Is.False);
            Assert.That(mark.Note, Is.EqualTo("oncemore"));
            Assert.That(mark.Tag, Is.EqualTo("Stumble or hesitation"));
            Assert.That(mark.ClockSegmentId, Is.EqualTo(1));
            Assert.That(mark.Seconds, Is.GreaterThanOrEqualTo(0));
            Assert.That(observations, Is.EqualTo(plainObservations), "a bookmark is no observation");
            Assert.That(report.IsPartialAnalysis, Is.False);
            Assert.That(report.DecodedMeasurements, Has.Length.EqualTo(plain.DecodedMeasurements.Length));
            Assert.That(again.EvidenceDigest, Is.EqualTo(report.EvidenceDigest));
            Assert.That(again.Bookmarks, Is.EqualTo(report.Bookmarks));
        });
    }

    [Test]
    public async Task ACodeIsMarkedOnceAndALampChangeEachTime()
    {
        (DiagnosticInvestigationReport report, _, _) = await RecordAsync("marks-03", static (_, _) => { }, cycles: 5);

        Assert.Multiple(() =>
        {
            Assert.That(report.Bookmarks.Where(static b => b.Kind == EventBookmarkKind.AutoDtcAppeared).Select(static b => b.Note), Is.EqualTo(CodeMarks));
            Assert.That(report.Bookmarks.Where(static b => b.Kind == EventBookmarkKind.AutoMilChanged).Select(static b => b.Note), Is.EqualTo(LampMarks));
        });
    }

    [Test]
    public async Task MoreThanTheLimitIsDroppedAndTheRecordingGoesOn()
    {
        int accepted = 0;
        (DiagnosticInvestigationReport report, _, _) = await RecordAsync("marks-04", (source, call) =>
        {
            if (call == 1)
            {
                for (int i = 0; i < EventBookmarkRecord.MaxBookmarksPerSession + 50; i++)
                {
                    accepted += source.MarkEvent(EventBookmarkKind.ManualMark) ? 1 : 0;
                }
            }
        });

        Assert.Multiple(() =>
        {
            Assert.That(accepted, Is.LessThanOrEqualTo(EventBookmarkRecord.MaxBookmarksPerSession));
            Assert.That(report.Bookmarks, Has.Length.EqualTo(EventBookmarkRecord.MaxBookmarksPerSession));
            Assert.That(report.Answers!.Of(0x03), Is.EqualTo(ReadAnswer.Answered));
            Assert.That(report.IsPartialAnalysis, Is.False);
        });
    }

    /// <param name="during">Called for each answer the source reports, with its number.</param>
    private static async Task<(DiagnosticInvestigationReport, DiagnosticInvestigationReport, long)> RecordAsync(
        string sessionId,
        Action<ElmObservationSource, int> during,
        Action<ElmObservationSource>? before = null,
        Action<ElmObservationSource>? after = null,
        int cycles = 3)
    {
        using var workspace = new TempWorkspace("ovl-bookmarks");
        var store = new SqliteSessionStore(workspace.RootPath);
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator);
        int lampAsked = 0;
        await using var transport = new ScriptedElmTransport(
            (cmd, _) => cmd switch
            {
                "ATDPN" => "6\r>",
                "0100" => "7E8 06 41 00 80 10 00 00\r>",
                "03" => "7E8 04 43 01 01 71\r>",
                "07" => "7E8 04 47 01 01 71\r>",
                "0A" => "7E8 02 4A 00\r>",
                // Off, on, on, off, off: two changes.
                "0101" => ++lampAsked is 2 or 3 ? "7E8 06 41 01 81 07 65 00\r>" : "7E8 06 41 01 00 07 65 00\r>",
                "010C" => "7E8 04 41 0C 0C 80\r>",
                _ => cmd.StartsWith("AT", StringComparison.Ordinal) ? "OK\r>" : "NO DATA\r>",
            },
            chunkSize: 1000);
        await session.ConnectAsync(transport);
        int calls = 0;
        ElmObservationSource? source = null;
        source = session.CreateRecordingSource(
            [.. ElmOperationPolicy.PolledMeasurementOperations.Where(static o => o.WireCommand is "0101" or "010C")],
            TimeSpan.Zero, cycles, _ => during(source!, ++calls));
        long observations;
        await using (source)
        {
            before?.Invoke(source);
            RecordingResult result = await RecordingCoordinator.RecordAsync(source, store, RecordingOptions.Default, sessionId);
            observations = result.CommittedObservationCount;
            after?.Invoke(source);
        }

        async Task<DiagnosticInvestigationReport> ReplayAsync()
        {
            await using var reader = await store.OpenTerminalSnapshotAsync(sessionId);
            return await DiagnosticSessionReplay.InvestigateSessionAsync(reader);
        }

        return (await ReplayAsync(), await ReplayAsync(), observations);
    }
}
