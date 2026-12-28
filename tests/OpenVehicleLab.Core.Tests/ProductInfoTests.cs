using NUnit.Framework;

namespace OpenVehicleLab.Core.Tests;

[TestFixture]
public sealed class ProductInfoTests
{
    [Test]
    public void CurrentDescribesOfflineFoundationWithoutPhysicalHardware()
    {
        ProductInfo info = ProductInfo.Current;
        Assert.That(info.Name, Is.EqualTo("OpenVehicleLab"));
        Assert.That(info.Summary, Is.Not.Empty);
        Assert.That(info.Stage, Does.Contain("offline"));
        Assert.That(info.SupportsPhysicalHardware, Is.False);
    }

    [TestCase("")]
    [TestCase("   ")]
    public void ConstructorRejectsEmptyName(string invalidName)
    {
        Assert.Throws<ArgumentException>(() =>
            new ProductInfo(invalidName, "Summary", "Stage", false)
        );
    }
}
