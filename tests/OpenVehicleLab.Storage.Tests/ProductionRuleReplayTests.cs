using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>CAR-59 over saved sessions. All data is invented, also where the session is labelled physical.</summary>
[TestFixture]
public sealed class ProductionRuleReplayTests
{
    private const string SessionId = "rules-replay";

    /// <summary>Coolant at -40 degC with 20 % between the fuel banks.</summary>
    private static readonly (double, byte[])[] Extreme =
    [
        (1, [0x41, 0x0C, 0x0D, 0x48]), (1.1, [0x41, 0x05, 0x00]), (1.2, [0x41, 0x0F, 0x41]),
        (1.3, [0x41, 0x07, 0x9A]), (1.4, [0x41, 0x09, 0x80]), (2.1, [0x41, 0x05, 0x00]), (3.1, [0x41, 0x05, 0x00]),
    ];

    [TestCase(EvidenceOrigin.Physical, 0)]
    [TestCase(EvidenceOrigin.Unknown, 0)]
    [TestCase(EvidenceOrigin.Synthetic, 3)]
    public async Task TheSavedOriginDecidesWhetherDemonstrationRulesRun(EvidenceOrigin origin, int demonstrations)
    {
        using var workspace = new TempWorkspace("ovl-rules");
        SqliteSessionStore store = await RecordAsync(workspace, origin, Extreme);
        DiagnosticInvestigationReport report = await InvestigateAsync(store);

        Assert.That(report.CalculatedFindings.Count(f => f.IsSyntheticDemonstration), Is.EqualTo(demonstrations));
        Assert.That(report.ProductionRules!.Findings.Select(f => f.RuleId), Is.EqualTo(new List<string> { "U1" }));
        Assert.That(report.ProductionRules.DisabledUnsourcedRules, Has.Length.EqualTo(12));
    }

    [Test]
    public async Task TheSameSessionAlwaysGivesTheSameFindingsAndKeepsItsDigest()
    {
        using var workspace = new TempWorkspace("ovl-rules");
        SqliteSessionStore store = await RecordAsync(workspace, EvidenceOrigin.Physical, Extreme);
        string digest = await DigestAsync(store);
        DiagnosticInvestigationReport first = await InvestigateAsync(store);
        DiagnosticInvestigationReport second = await InvestigateAsync(store);

        Assert.That(JsonSerializer.SerializeToUtf8Bytes(second.ProductionRules), Is.EqualTo(JsonSerializer.SerializeToUtf8Bytes(first.ProductionRules)));
        Assert.That((first.EvidenceDigest, second.EvidenceDigest, await DigestAsync(store)), Is.EqualTo((digest, digest, digest)));
        Assert.That(first.ProductionRules!.Findings.SelectMany(f => f.EvidenceReferences).All(r => r.IsPersisted && r.SessionId == SessionId), Is.True);
    }

    [Test]
    public async Task ASavedRecordingOfTwoThousandRepliesIsAnalysedToTheEndAndTakesCitedLimits()
    {
        // Ten replies a second. Coolant rises one degree every 20 s, from 20 degC.
        (double, byte[])[] drive = [.. Enumerable.Range(0, 2_000).Select(i => (i / 10d,
            i % 2 == 0 ? new byte[] { 0x41, 0x0C, 0x0C, 0x80 } : [0x41, 0x05, (byte)(60 + (i / 200))]))];
        using var workspace = new TempWorkspace("ovl-rules");
        SqliteSessionStore store = await RecordAsync(workspace, EvidenceOrigin.Physical, drive);
        var limits = new RuleThresholdPack([new("R5", "min_warmup_rate", 5, "degC/min", "Invented for this test", "Page 1")]);
        DiagnosticInvestigationReport report = await InvestigateAsync(store, limits);

        Assert.That((report.IsPartialAnalysis, report.ObservedRawResponses.Length), Is.EqualTo((false, 2_000)));

        // 9 degC between 0.1 s and 199.9 s: 9 * 60 / 199.8 = 2.7027.
        Assert.That(report.DerivedSignals!.Samples.Single(s => s.SignalId == DerivedSignalCatalog.CoolantWarmupRate).Value, Is.EqualTo(2.7027m));
        Assert.That(report.ProductionRules!.Findings.Single(f => f.RuleId == "R5").ThresholdUsed, Is.EqualTo("min_warmup_rate = 5 degC/min"));
    }

    private static async Task<SqliteSessionStore> RecordAsync(TempWorkspace workspace, EvidenceOrigin origin, (double, byte[])[] replies)
    {
        var store = new SqliteSessionStore(workspace.RootPath);
        await using var source = new ScriptedObdSource(origin, replies);
        await RecordingCoordinator.RecordAsync(source, store, RecordingOptions.Default, SessionId);
        return store;
    }

    private static async Task<string> DigestAsync(SqliteSessionStore store)
    {
        await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(SessionId);
        return (await ReplayEngine.ReplayAsync(reader)).EvidenceDigest;
    }

    private static async Task<DiagnosticInvestigationReport> InvestigateAsync(SqliteSessionStore store, RuleThresholdPack? limits = null)
    {
        await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(SessionId);
        return await DiagnosticSessionReplay.InvestigateSessionAsync(reader, null, null, null, sampleWindow: null, ruleThresholds: limits);
    }
}
