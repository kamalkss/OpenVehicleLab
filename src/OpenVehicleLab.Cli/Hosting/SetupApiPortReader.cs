using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace OpenVehicleLab.Cli.Hosting;

/// <summary>
/// Thin Windows Plug and Play reader: lists Ports-class devices that are present right now and reads, for each, its COM
/// name, instance id, last-arrival time and parent. It never opens a serial port and holds no decision logic; the
/// result is interpreted by <see cref="PresentEndpointMapper"/>. Not unit-tested against real devices by design.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class SetupApiPortReader
{
    /// <summary>DIGCF_PRESENT from the Windows SDK: only devices that are plugged in now, never the registry history.</summary>
    internal const uint ClassDevsFlags = 0x2;

    private const int MaxDevices = 4096;
    private const int IdBufferChars = 512;
    private const uint DicsFlagGlobal = 0x1;
    private const uint DirRegDev = 0x1;
    private const uint KeyQueryValue = 0x1;
    private const uint DevPropTypeFileTime = 0x10;
    private const uint CrSuccess = 0;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    // GUID_DEVCLASS_PORTS
    private static readonly Guid PortsClass = new("4D36E978-E325-11CE-BFC1-08002BE10318");

    // DEVPKEY_Device_LastArrivalDate
    private static readonly DevPropKey LastArrivalDate = new(new Guid("83DA6326-97A6-4088-9453-A1923F573B29"), 102);

    public static IReadOnlyList<PresentPortDevice> ReadPresentPorts()
    {
        Guid portsClass = PortsClass;
        using DeviceInfoSet set = SetupDiGetClassDevsW(ref portsClass, null, IntPtr.Zero, ClassDevsFlags);
        if (set.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The present serial devices could not be listed.");
        }

        var result = new List<PresentPortDevice>();
        for (uint index = 0; index < MaxDevices; index++)
        {
            var data = new SpDevinfoData { CbSize = (uint)Marshal.SizeOf<SpDevinfoData>() };
            if (!SetupDiEnumDeviceInfo(set, index, ref data))
            {
                break;
            }

            string? port = ReadPortName(set, ref data);
            string? instanceId = ReadInstanceId(data.DevInst);
            if (string.IsNullOrWhiteSpace(port) || instanceId is null)
            {
                continue;
            }

            string? parentId = null;
            long? parentArrival = null;
            if (CM_Get_Parent(out uint parent, data.DevInst, 0) == CrSuccess)
            {
                parentId = ReadInstanceId(parent);
                parentArrival = ReadArrival(parent);
            }

            result.Add(new PresentPortDevice(port, instanceId, ReadArrival(data.DevInst), parentId, parentArrival));
        }

        return result;
    }

    private static string? ReadPortName(DeviceInfoSet set, ref SpDevinfoData data)
    {
        IntPtr raw = SetupDiOpenDevRegKey(set, ref data, DicsFlagGlobal, 0, DirRegDev, KeyQueryValue);
        if (raw == InvalidHandleValue || raw == IntPtr.Zero)
        {
            return null;
        }

        using var handle = new SafeRegistryHandle(raw, ownsHandle: true);
        using RegistryKey key = RegistryKey.FromHandle(handle);
        return key.GetValue("PortName") as string;
    }

    private static string? ReadInstanceId(uint devInst)
    {
        char[] buffer = new char[IdBufferChars];
        if (CM_Get_Device_IDW(devInst, buffer, (uint)buffer.Length, 0) != CrSuccess)
        {
            return null;
        }

        int end = Array.IndexOf(buffer, '\0');
        return new string(buffer, 0, end < 0 ? buffer.Length : end);
    }

    private static long? ReadArrival(uint devInst)
    {
        byte[] buffer = new byte[8];
        uint size = (uint)buffer.Length;
        DevPropKey key = LastArrivalDate;
        uint status = CM_Get_DevNode_PropertyW(devInst, ref key, out uint type, buffer, ref size, 0);
        // Any failure, a different type or an unexpected size means "no arrival time"; the authorizer then denies.
        return status == CrSuccess && type == DevPropTypeFileTime && size == buffer.Length
            ? BitConverter.ToInt64(buffer, 0)
            : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevinfoData
    {
        public uint CbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct DevPropKey(Guid fmtid, uint pid)
    {
        public readonly Guid Fmtid = fmtid;
        public readonly uint Pid = pid;
    }

    private sealed class DeviceInfoSet : SafeHandleMinusOneIsInvalid
    {
        public DeviceInfoSet()
            : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() => SetupDiDestroyDeviceInfoList(handle);
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern DeviceInfoSet SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(DeviceInfoSet set, uint memberIndex, ref SpDevinfoData data);

    [DllImport("setupapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr SetupDiOpenDevRegKey(DeviceInfoSet set, ref SpDevinfoData data, uint scope, uint hwProfile, uint keyType, uint samDesired);

    [DllImport("setupapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("cfgmgr32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Get_Parent(out uint parentDevInst, uint devInst, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Get_Device_IDW(uint devInst, [Out] char[] buffer, uint bufferLength, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint CM_Get_DevNode_PropertyW(uint devInst, ref DevPropKey propertyKey, out uint propertyType, [Out] byte[] propertyBuffer, ref uint propertyBufferSize, uint flags);
}
