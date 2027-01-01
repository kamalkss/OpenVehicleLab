using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Enhanced;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Which modules a fault scan may ask, and which addresses nobody may ask.</summary>
[TestFixture]
public sealed class BrandSafeModuleCatalogTests
{
    [TestCase("780", "788")]
    [TestCase("715", "77F")]
    [TestCase("737", "73F")]
    [TestCase("7DF", "7E7")]
    [TestCase("77F", "787")]
    [TestCase("18DA53F1", "18DAF153")]
    [TestCase("18DAB0F1", "18DAF1B0")]
    public void AirbagCameraAndBroadcastAddressesAreNeverAllowed(string tx, string rx) =>
        Assert.That(EnhancedReadGuard.AddressProblem(new EnhancedTarget(tx, rx)), Is.Not.Null);

    [TestCase(0xF190)]
    [TestCase(0xF802)]
    public void TheVehicleNumberIsNeverARead(int identifier) =>
        Assert.That(EnhancedReadGuard.ServiceRefusal([0x22, (byte)(identifier >> 8), (byte)identifier]), Is.Not.Null);

    [Test]
    public void EveryListedModuleIsAllowedByTheGuardAndListedOnce([Values] CarBrandFamily family)
    {
        IReadOnlyList<CatalogModule> modules = BrandSafeModuleCatalog.For(family);

        Assert.Multiple(() =>
        {
            Assert.That(modules.Select(static m => EnhancedReadGuard.AddressProblem(m.Target)), Has.All.Null);
            Assert.That(modules.Select(static m => m.Target).Distinct().Count(), Is.EqualTo(modules.Count));
            Assert.That(modules.SelectMany(static m => new[] { m.Target.TxCanId, m.Target.RxCanId }),
                Has.None.AnyOf("780", "788", "715", "77F", "737", "73F", "7DF", "18DA53F1", "18DAB0F1", "18DAF153", "18DAF1B0"));
        });
    }

    [TestCase(CarBrandFamily.Generic, "7E8 7E9")]
    [TestCase(CarBrandFamily.BmwMini, "7E8 7E9")]
    [TestCase(CarBrandFamily.MercedesBenz, "7E8 7E9")]
    [TestCase(CarBrandFamily.VolvoPsaRenaultFiat, "7E8 7E9")]
    [TestCase(CarBrandFamily.NissanSubaruMitsubishiSuzuki, "7E8 7E9")]
    [TestCase(CarBrandFamily.ToyotaLexus, "7E8 7E9 7EA 7EB 7B8 7C8 7CC 758:2A")]
    [TestCase(CarBrandFamily.HondaAcura, "18DAF110 18DAF118 18DAF128 18DAF130 18DAF160")]
    [TestCase(CarBrandFamily.MazdaFordEu, "7E8 7E9 768 728 738 73B")]
    [TestCase(CarBrandFamily.Vag, "7E8 7E9 77D 77E 77A 77C 7B0")]
    public void EachMakeGroupHasExactlyItsOwnList(CarBrandFamily family, string answers) =>
        Assert.That(string.Join(' ', BrandSafeModuleCatalog.For(family).Select(static m => m.Target.Module)), Is.EqualTo(answers));

    [TestCase("713", "77D", true)]
    [TestCase("746", "7B0", true)]
    [TestCase("713", "77E", false)]
    [TestCase("713", "71B", true)]
    [TestCase("701", "77D", false)]
    public void AReplyThatIsNotEightAboveIsAllowedOnlyForAListedPair(string tx, string rx, bool allowed) =>
        Assert.That(EnhancedReadGuard.AddressProblem(new EnhancedTarget(tx, rx)) is null, Is.EqualTo(allowed));
}
