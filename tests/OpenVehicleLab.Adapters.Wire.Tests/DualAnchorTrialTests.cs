using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire.Enhanced;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>The bounds of a dual-anchor trial (gate G4), against an invented adapter only.</summary>
[TestFixture]
public sealed class DualAnchorTrialTests
{
    private static readonly string[] OnePair = ["7E0 2101", "7E0 0105"];
    private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

    private static PretendEnhancedAdapter Engine() =>
        new PretendEnhancedAdapter().Answer("7E0 2101", "610150").Answer("7E0 0105", "410550");

    private Task<ElmEnhancedReadExecutor> Start(PretendEnhancedAdapter adapter, string signal = "test.candidate", string? json = null) =>
        ElmEnhancedReadExecutor.StartForTrialAsync(
            adapter, CandidatePack.Load(json), signal, TimeSpan.FromMinutes(30), new ElmEnhancedReadOptions { Clock = () => _now });

    [Test]
    public async Task APairIsTheCandidateThenTheAnchorAndTwentyPairsAreTheLimit()
    {
        PretendEnhancedAdapter adapter = Engine();
        await using ElmEnhancedReadExecutor executor = await Start(adapter);

        for (int pair = 0; pair < DualAnchorTrialPlan.MaxTrialPairs; pair++)
        {
            await executor.ReadCandidatePairAsync(0x05, CancellationToken.None);
        }

        Assert.ThrowsAsync<InvalidOperationException>(() => executor.ReadCandidatePairAsync(0x05, CancellationToken.None));
        Assert.That(DualAnchorTrialPlan.MaxTrialPairs, Is.EqualTo(20));
        Assert.That(adapter.Asked.Take(2), Is.EqualTo(OnePair));
        Assert.That(adapter.Asked, Has.Count.EqualTo(40));
    }

    [Test]
    public async Task NoPairStartsAfterTwoMinutes()
    {
        PretendEnhancedAdapter adapter = Engine();
        await using ElmEnhancedReadExecutor executor = await Start(adapter);
        await executor.ReadCandidatePairAsync(0x05, CancellationToken.None);

        _now += DualAnchorTrialPlan.MaxTrialDuration;

        Assert.ThrowsAsync<InvalidOperationException>(() => executor.ReadCandidatePairAsync(0x05, CancellationToken.None));
        Assert.That(adapter.Asked, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task OnlyAListedAnchorAndTheTrialPairCanBeRead()
    {
        PretendEnhancedAdapter adapter = Engine();
        await using ElmEnhancedReadExecutor executor = await Start(adapter);
        ImmutableArray<byte> candidate = [0x21, 0x01];

        Assert.ThrowsAsync<InvalidOperationException>(() => executor.ReadCandidatePairAsync(0x00, CancellationToken.None));
        Assert.ThrowsAsync<InvalidOperationException>(() => executor.ReadSignalAsync(new("7E0", "7E8"), candidate, CancellationToken.None));
        Assert.ThrowsAsync<InvalidOperationException>(() => executor.ReadStandardAsync(new("7E0", "7E8"), [0x04], CancellationToken.None));
        Assert.That(adapter.Asked, Is.Empty);
    }

    [TestCase("test.verified", "7E0", "7E8")]
    [TestCase("test.absent", "7E0", "7E8")]
    [TestCase("test.candidate", "780", "788")]
    [TestCase("test.candidate", "715", "77F")]
    [TestCase("test.candidate", "7DF", "7E8")]
    public void AVerifiedSignalOrAnExcludedModuleIsNeverTried(string signal, string tx, string rx)
    {
        PretendEnhancedAdapter adapter = Engine();

        Assert.ThrowsAsync<InvalidOperationException>(() => Start(adapter, signal, CandidatePack.Json(tx, rx)));
        Assert.That(adapter.Asked, Is.Empty);
    }
}
