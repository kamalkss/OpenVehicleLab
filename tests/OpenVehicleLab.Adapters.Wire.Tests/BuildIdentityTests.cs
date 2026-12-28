using NUnit.Framework;
using OpenVehicleLab.Cli.Hosting;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>SB05 row 5.7: the build id covers every OpenVehicleLab assembly in the process, not only the CLI module.</summary>
[TestFixture]
public sealed class BuildIdentityTests
{
    private static readonly Guid CliMvid = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CoreMvid = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid StorageMvid = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static KeyValuePair<string, Guid>[] Inputs(Guid core) =>
    [
        new("ovl", CliMvid),
        new("OpenVehicleLab.Core", core),
        new("OpenVehicleLab.Storage.Sqlite", StorageMvid),
    ];

    [Test]
    public void ACoreOnlyChangeAltersTheBuildId() =>
        Assert.That(BuildIdentity.Compute(Inputs(Guid.Parse("44444444-4444-4444-4444-444444444444"))), Is.Not.EqualTo(BuildIdentity.Compute(Inputs(CoreMvid))));

    [Test]
    public void TheSameAssembliesGiveTheSameIdRegardlessOfOrder()
    {
        KeyValuePair<string, Guid>[] forward = Inputs(CoreMvid);
        Assert.That(BuildIdentity.Compute(forward.Reverse()), Is.EqualTo(BuildIdentity.Compute(forward)));
        Assert.That(BuildIdentity.Compute(forward), Is.EqualTo(BuildIdentity.Compute(Inputs(CoreMvid))));
    }

    [Test]
    public void AddingRemovingOrRenamingAnAssemblyAltersTheId()
    {
        string baseline = BuildIdentity.Compute(Inputs(CoreMvid));
        Assert.That(BuildIdentity.Compute(Inputs(CoreMvid).Take(2)), Is.Not.EqualTo(baseline));
        Assert.That(BuildIdentity.Compute([.. Inputs(CoreMvid), new("OpenVehicleLab.Extra", Guid.NewGuid())]), Is.Not.EqualTo(baseline));
        Assert.That(BuildIdentity.Compute([new("ovl", CliMvid), new("OpenVehicleLab.Core.Renamed", CoreMvid), new("OpenVehicleLab.Storage.Sqlite", StorageMvid)]), Is.Not.EqualTo(baseline));
    }

    [Test]
    public void IdIsLowercaseHexOfFixedLength()
    {
        string id = BuildIdentity.Compute(Inputs(CoreMvid));
        Assert.That(id, Has.Length.EqualTo(64));
        Assert.That(id, Does.Match("^[0-9a-f]{64}$"));
    }

    [Test]
    public void EmptyInputIsRejectedSoAnUnreadableBuildCanNeverMatchAGrant() =>
        Assert.Throws<ArgumentException>(() => BuildIdentity.Compute([]));

    [Test]
    public void ProductionInputsIncludeTheCliAndCoreModulesWhereTheAuthorizerLives()
    {
        IReadOnlyList<KeyValuePair<string, Guid>> inputs = BuildIdentity.CollectInputs(typeof(PhysicalOpenServices).Assembly);
        Assert.That(inputs.Select(i => i.Key), Does.Contain("ovl"));
        KeyValuePair<string, Guid> core = inputs.Single(i => i.Key == "OpenVehicleLab.Core");
        Assert.That(core.Value, Is.EqualTo(typeof(OpenAuthorizer).Module.ModuleVersionId));
        Assert.That(inputs.Single(i => i.Key == "ovl").Value, Is.EqualTo(typeof(PhysicalOpenServices).Module.ModuleVersionId));
        Assert.That(inputs.Select(i => i.Key), Is.Unique);
    }

    [Test]
    public void ProductionInputsOnlyContainOpenVehicleLabAssemblies() =>
        Assert.That(BuildIdentity.CollectInputs(typeof(PhysicalOpenServices).Assembly).Select(i => i.Key),
            Has.All.Matches<string>(name => name == "ovl" || name.StartsWith("OpenVehicleLab.", StringComparison.Ordinal)));

    [Test]
    public void CurrentBuildIdIsDerivedFromAllInputsNotFromTheCliModuleAlone()
    {
        string current = PhysicalOpenServices.CurrentBuildId();
        Assert.That(current, Is.Not.EqualTo(typeof(PhysicalOpenServices).Module.ModuleVersionId.ToString("N")));
        Assert.That(current, Is.EqualTo(BuildIdentity.Compute(BuildIdentity.CollectInputs(typeof(PhysicalOpenServices).Assembly))));
    }
}
