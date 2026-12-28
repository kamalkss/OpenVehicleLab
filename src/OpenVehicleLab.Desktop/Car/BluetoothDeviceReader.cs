using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using OpenVehicleLab.Adapters.Wire;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>
/// Lists classic Bluetooth devices with the Windows Bluetooth API: paired ones, and unpaired ones that answer a
/// radio search. It connects to none of them. Low-energy (BLE) devices are not found this way.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class BluetoothDeviceReader
{
    private const int ErrorNoMoreItems = 259;

    /// <summary>Takes about ten seconds, the length of the radio search.</summary>
    public static IReadOnlyList<BluetoothDeviceSeen> Search()
    {
        var search = new SearchParams
        {
            Size = Marshal.SizeOf<SearchParams>(),
            ReturnAuthenticated = 1,
            ReturnRemembered = 1,
            ReturnUnknown = 1,
            ReturnConnected = 1,
            IssueInquiry = 1,
            TimeoutMultiplier = 8, // units of 1.28 s
        };
        var info = new DeviceInfo { Size = Marshal.SizeOf<DeviceInfo>() };
        var found = new List<BluetoothDeviceSeen>();
        IntPtr handle = BluetoothFindFirstDevice(ref search, ref info);
        if (handle == IntPtr.Zero)
        {
            int error = Marshal.GetLastWin32Error();
            return error == ErrorNoMoreItems
                ? found
                : throw new Win32Exception(error, "Windows could not search for Bluetooth devices. Check that Bluetooth is on.");
        }

        try
        {
            do
            {
                bool paired = info.Authenticated != 0 || info.Remembered != 0;
                found.Add(new BluetoothDeviceSeen(info.Address, info.Name, paired, Nearby: !paired || info.Connected != 0));
            }
            while (BluetoothFindNextDevice(handle, ref info));
        }
        finally
        {
            BluetoothFindDeviceClose(handle);
        }

        return found;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SearchParams
    {
        public int Size;
        public int ReturnAuthenticated;
        public int ReturnRemembered;
        public int ReturnUnknown;
        public int ReturnConnected;
        public int IssueInquiry;
        public byte TimeoutMultiplier;
        public IntPtr Radio;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DeviceInfo
    {
        public int Size;
        public ulong Address;
        public uint ClassOfDevice;
        public int Connected;
        public int Remembered;
        public int Authenticated;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public ushort[] LastSeen;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public ushort[] LastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
        public string Name;
    }

    [DllImport("bthprops.cpl", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr BluetoothFindFirstDevice(ref SearchParams search, ref DeviceInfo info);

    [DllImport("bthprops.cpl", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindNextDevice(IntPtr find, ref DeviceInfo info);

    [DllImport("bthprops.cpl")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindDeviceClose(IntPtr find);
}
