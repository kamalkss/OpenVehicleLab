using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Devices.Bluetooth;
using Windows.Devices.Radios;

namespace OpenVehicleLab.Desktop.Car.Wizard;

/// <summary>Looks at this PC only: Bluetooth switch, laptop battery and recording folder. It searches and connects nothing.</summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal static class PcReader
{
    private const byte NoBattery = 128;
    private const byte Unknown = 255;

    public static async Task<PcState> ReadAsync(string recordingFolder)
    {
        bool? bluetooth = await ReadBluetoothAsync().ConfigureAwait(false);
        (int? percent, bool? charger) = ReadBattery();
        (long? free, string? problem) = await Task.Run(() => ReadFolder(recordingFolder)).ConfigureAwait(false);
        return new PcState(bluetooth, percent, charger, free, problem);
    }

    /// <summary>Creates the folder if needed and proves that a file can be written there.</summary>
    internal static (long? FreeBytes, string? Problem) ReadFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            string probe = Path.Combine(folder, $".ovl-write-test-{Guid.NewGuid():N}");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (null, ex.Message);
        }

        try
        {
            return (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (null, null); // For example a network folder.
        }
    }

    private static async Task<bool?> ReadBluetoothAsync()
    {
        try
        {
            BluetoothAdapter? adapter = await BluetoothAdapter.GetDefaultAsync().AsTask().ConfigureAwait(false);
            Radio? radio = adapter is null ? null : await adapter.GetRadioAsync().AsTask().ConfigureAwait(false);
            return radio is null ? null : radio.State == RadioState.On;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static (int? Percent, bool? Charger) ReadBattery()
    {
        if (!GetSystemPowerStatus(out PowerStatus status) || status.BatteryFlag == Unknown || (status.BatteryFlag & NoBattery) != 0)
        {
            return (null, null);
        }

        return (status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : null, status.ACLineStatus switch { 0 => false, 1 => true, _ => null });
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);
}

/// <summary>Keeps this PC from going to sleep during a reading, which would cut the link. Start and dispose it on the same thread.</summary>
internal sealed class KeepAwake : IDisposable
{
    private const uint Continuous = 0x80000000;
    private const uint SystemRequired = 0x00000001;

    public KeepAwake() => _ = SetThreadExecutionState(Continuous | SystemRequired);

    public void Dispose() => _ = SetThreadExecutionState(Continuous);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint SetThreadExecutionState(uint flags);
}
