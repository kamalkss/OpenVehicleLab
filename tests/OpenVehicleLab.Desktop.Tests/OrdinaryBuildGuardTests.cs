#if !OVL_CAR
using NUnit.Framework;

namespace OpenVehicleLab.Desktop.Tests;

[TestFixture]
public sealed class OrdinaryBuildGuardTests
{
    private static readonly string[] CarOnlyTypes = ["PermissionWriter", "PermissionPanel", "WinRtBle", "BluetoothDeviceReader", "SerialPort", "BenchSerial", "Win32J2534", "J2534Route", "J2534AdapterView", "MultiModule", "ModuleFaultReader", "MakeGroupPicker", "EnhancedSensor", "EnhancedPack", "DualAnchorTrialModel", "BatteryGuard", "LinkReader", "Try250Kbit"];

    [Test]
    public void TheOrdinaryAppHasNoSerialBluetoothOrPermissionWritingCode()
    {
        var app = typeof(MainWindow).Assembly;

        string[] references = [.. app.GetReferencedAssemblies().Select(r => r.Name!)];
        Assert.That(references, Has.None.EqualTo("System.IO.Ports"));
        Assert.That(references, Has.None.EqualTo("Microsoft.Windows.SDK.NET"));
        Assert.That(references, Has.None.EqualTo("WinRT.Runtime"));

        string[] types = [.. app.GetTypes().Select(t => t.FullName!)];
        foreach (string name in CarOnlyTypes)
        {
            Assert.That(types, Has.None.Contains(name));
        }
    }
}
#endif
