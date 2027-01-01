using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire.Enhanced;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>Fault codes of listed modules, without a vehicle definition (gate G4, ADR 0007).</summary>
[TestFixture]
public sealed class CatalogModuleScanTests
{
    private static readonly EnhancedTarget VagBrakes = new("713", "77D");

    private static Task<ElmEnhancedReadExecutor> Start(PretendEnhancedAdapter adapter, CarBrandFamily family) =>
        ElmEnhancedReadExecutor.StartForListedFaultsAsync(adapter, family, TimeSpan.FromMinutes(5));

    [Test]
    public async Task AListedModuleWithAnUnusualReplyAddressIsAskedForItsFaults()
    {
        var adapter = new PretendEnhancedAdapter { Raw = { ["1902FF"] = "77D 07 59 02 FF C1 00 00 09\r\r>" } };
        await using ElmEnhancedReadExecutor executor = await Start(adapter, CarBrandFamily.Vag);

        var outcomes = await executor.ReadModuleDtcsAsync(VagBrakes, includeSnapshotsAndExtended: false, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(adapter.Commands, Does.Contain("ATSH 713").And.Contain("ATCRA 77D"));
            Assert.That((outcomes.Single().Status, outcomes.Single().Record.SourceEcu), Is.EqualTo((EnhancedReadStatus.Answered, "77D")));
        });
    }

    [Test]
    public async Task NothingOutsideTheChosenListIsAskedAndNothingButFaults()
    {
        var adapter = new PretendEnhancedAdapter();
        await using ElmEnhancedReadExecutor executor = await Start(adapter, CarBrandFamily.Generic);
        int sent = adapter.Commands.Count;

        Assert.ThrowsAsync<InvalidOperationException>(() => executor.ReadModuleDtcsAsync(VagBrakes, false, CancellationToken.None));
        Assert.ThrowsAsync<InvalidOperationException>(() => executor.ReadSignalAsync(new("7E0", "7E8"), [0x22, 0x10, 0x00], CancellationToken.None));
        Assert.That(adapter.Commands, Has.Count.EqualTo(sent));
    }

    [TestCase("580152012F", EnhancedReadStatus.Answered)]
    [TestCase("7F1811", EnhancedReadStatus.Refused)]
    public async Task AModuleWithoutService19IsAskedOnceTheOlderWay(string reply, EnhancedReadStatus status)
    {
        var adapter = new PretendEnhancedAdapter().Answer("7B0 1902FF", "7F1911").Answer("7B0 1800FF00", reply);
        await using ElmEnhancedReadExecutor executor = await Start(adapter, CarBrandFamily.ToyotaLexus);

        var outcomes = await executor.ReadModuleDtcsAsync(new("7B0", "7B8"), includeSnapshotsAndExtended: true, CancellationToken.None);

        Assert.That(adapter.Asked, Is.EqualTo((string[])["7B0 1902FF", "7B0 1800FF00"]));
        Assert.That((outcomes[^1].Status, outcomes[^1].Record.RequestedService), Is.EqualTo((status, (byte?)0x18)));
    }

    [TestCase("7F1931")]
    [TestCase("7F1933")]
    public async Task AnyOtherRefusalIsNotFollowedByTheOlderRequest(string refusal)
    {
        var adapter = new PretendEnhancedAdapter().Answer("7B0 1902FF", refusal);
        await using ElmEnhancedReadExecutor executor = await Start(adapter, CarBrandFamily.ToyotaLexus);

        await executor.ReadModuleDtcsAsync(new("7B0", "7B8"), false, CancellationToken.None);

        Assert.That(adapter.Asked, Is.EqualTo((string[])["7B0 1902FF"]));
    }

    [Test]
    public async Task TheListedModuleBehindTheGatewayMayBeAsked()
    {
        var adapter = new PretendEnhancedAdapter();
        await using ElmEnhancedReadExecutor executor = await Start(adapter, CarBrandFamily.ToyotaLexus);

        var outcomes = await executor.ReadModuleDtcsAsync(new("750", "758", 0x2A), false, CancellationToken.None);

        Assert.That(outcomes.Single().Status, Is.EqualTo(EnhancedReadStatus.NoAnswer));
        Assert.That(adapter.Asked, Is.EqualTo((string[])["750:2A 1902FF"]));
    }
}
