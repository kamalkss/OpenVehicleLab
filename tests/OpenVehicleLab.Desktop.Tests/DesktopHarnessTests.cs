using NUnit.Framework;

namespace OpenVehicleLab.Desktop.Tests;

[TestFixture]
public sealed class DesktopHarnessTests
{
    [Test]
    public void DesktopAssemblyAndWpfTypesAreAvailable()
    {
        Assert.That(typeof(MainWindow).Assembly.GetName().Name, Is.EqualTo("OpenVehicleLab.Desktop"));
        Assert.That(typeof(AcquisitionMonitor).Assembly, Is.SameAs(typeof(MainWindow).Assembly));
    }
}
