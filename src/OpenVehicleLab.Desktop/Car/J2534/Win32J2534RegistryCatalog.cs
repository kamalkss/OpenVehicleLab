using System.IO;
using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;
using OpenVehicleLab.Adapters.Wire;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>
/// The J2534 drivers installed on this PC, from the standard registry places. It only reads the registry: it writes
/// nothing and loads no driver.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class Win32J2534RegistryCatalog : IJ2534DriverCatalog
{
    private const string Version404 = @"SOFTWARE\PassThruSupport.04.04";
    private const string Version500 = @"SOFTWARE\PassThruSupport.05.00";

    // The 32-bit view of SOFTWARE is Wow6432Node. Those drivers are listed so that the person learns why they are unusable.
    private static readonly (RegistryView View, string Path, string Version)[] Places =
    [
        (RegistryView.Registry64, Version404, "04.04"),
        (RegistryView.Registry64, Version500, "05.00"),
        (RegistryView.Registry32, Version404, "04.04"),
    ];

    private static readonly (string Value, J2534Protocols Flag)[] ProtocolValues =
    [
        ("ISO15765", J2534Protocols.Iso15765),
        ("CAN", J2534Protocols.Can),
        ("ISO9141", J2534Protocols.Iso9141),
        ("ISO14230", J2534Protocols.Iso14230),
        ("CAN_FD", J2534Protocols.CanFd),
        ("DOIP", J2534Protocols.DoIp),
    ];

    public IReadOnlyList<J2534DriverRegistration> ReadInstalled()
    {
        var found = new List<J2534DriverRegistration>();
        foreach ((RegistryView view, string path, string version) in Places)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using RegistryKey? standard = root.OpenSubKey(path, writable: false);
                foreach (string name in standard?.GetSubKeyNames() ?? [])
                {
                    using RegistryKey? device = standard!.OpenSubKey(name, writable: false);
                    if (device is not null && From(version, value => device.GetValue(value)) is { } driver && !found.Contains(driver))
                    {
                        found.Add(driver);
                    }
                }
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
            {
                // A place that cannot be read lists nothing; the others are still read.
            }
        }

        return found;
    }

    /// <summary>One device's entry. Null when it names no driver file.</summary>
    internal static J2534DriverRegistration? From(string version, Func<string, object?> value) =>
        value("FunctionLibrary") is not string { Length: > 0 } library
            ? null
            : new J2534DriverRegistration(
                version,
                value("Vendor") as string ?? string.Empty,
                value("Name") as string ?? string.Empty,
                library,
                ProtocolValues.Aggregate(J2534Protocols.None, (all, protocol) => value(protocol.Value) is 1 ? all | protocol.Flag : all));
}
