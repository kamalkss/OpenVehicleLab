using System.Collections.Immutable;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using OpenVehicleLab.Adapters.Wire;

namespace OpenVehicleLab.Desktop.Car;

[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class Win32J2534LibraryLoader : IJ2534LibraryLoader
{
    public IJ2534Library Load(string functionLibraryPath)
    {
        nint module = NativeLibrary.Load(
            functionLibraryPath,
            typeof(Win32J2534LibraryLoader).Assembly,
            DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.SafeDirectories);
        try
        {
            return new Win32J2534NativeLibrary(
                name => NativeLibrary.TryGetExport(module, name, out nint address)
                    ? address
                    : throw new IOException($"The driver does not offer {name}, so it is not a J2534 {J2534DriverEntry.SupportedVersion} driver."),
                () => NativeLibrary.Free(module));
        }
        catch
        {
            NativeLibrary.Free(module);
            throw;
        }
    }
}

/// <summary>
/// Calls a J2534 04.04 driver. Only the functions for reading are looked up: programming voltage and periodic messages
/// are never asked of the driver, and the only I/O controls are the five named below.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class Win32J2534NativeLibrary : IJ2534Library
{
    private const int DataBytes = 4128;
    private const int TextBytes = 80;
    private const uint ReadVbatt = 0x03;
    private const uint FiveBaudInitIoctl = 0x04;
    private const uint FastInitIoctl = 0x05;
    private const uint ClearTxBuffer = 0x07;
    private const uint ClearRxBuffer = 0x08;
    private const uint PassFilter = 1;
    private const uint FlowControlFilter = 3;
    private const int NotSupported = 0x01;
    private const int InvalidIoctlValue = 0x05;
    private const int InvalidIoctlId = 0x0F;

    /// <summary>PASSTHRU_MSG of J2534-1 04.04. Its <c>unsigned long</c> fields are 32 bits on Windows.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct PassThruMessage
    {
        public uint ProtocolId;
        public uint RxStatus;
        public uint TxFlags;
        public uint Timestamp;
        public uint DataSize;
        public uint ExtraDataIndex;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = DataBytes)]
        public byte[] Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PassThruByteArray
    {
        public uint Count;
        public nint BytePointer;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int OpenCall(nint name, out uint deviceId);

    /// <summary>PassThruClose and PassThruDisconnect.</summary>
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int HandleCall(uint id);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int VersionCall(uint deviceId, nint firmware, nint dll, nint api);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int ConnectCall(uint deviceId, uint protocolId, uint flags, uint baudRate, out uint channelId);

    /// <summary>PassThruReadMsgs and PassThruWriteMsgs.</summary>
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int MessagesCall(uint channelId, nint message, ref uint count, uint timeout);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int FilterCall(uint channelId, uint type, nint mask, nint pattern, nint flowControl, out uint filterId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate int IoctlCall(uint handle, uint ioctlId, nint input, nint output);

    private readonly OpenCall _open;
    private readonly HandleCall _close;
    private readonly VersionCall _readVersion;
    private readonly ConnectCall _connect;
    private readonly HandleCall _disconnect;
    private readonly MessagesCall _read;
    private readonly MessagesCall _write;
    private readonly FilterCall _filter;
    private readonly IoctlCall _ioctl;
    private Action? _free;

    /// <param name="export">The address of one of the driver's functions, by name.</param>
    /// <param name="free">Unloads the driver.</param>
    internal Win32J2534NativeLibrary(Func<string, nint> export, Action free)
    {
        _open = Bind<OpenCall>(export, "PassThruOpen");
        _close = Bind<HandleCall>(export, "PassThruClose");
        _readVersion = Bind<VersionCall>(export, "PassThruReadVersion");
        _connect = Bind<ConnectCall>(export, "PassThruConnect");
        _disconnect = Bind<HandleCall>(export, "PassThruDisconnect");
        _read = Bind<MessagesCall>(export, "PassThruReadMsgs");
        _write = Bind<MessagesCall>(export, "PassThruWriteMsgs");
        _filter = Bind<FilterCall>(export, "PassThruStartMsgFilter");
        _ioctl = Bind<IoctlCall>(export, "PassThruIoctl");
        _free = free;
    }

    private static T Bind<T>(Func<string, nint> export, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(export(name));

    public uint Open()
    {
        Check(_open(0, out uint deviceId), "PassThruOpen");
        return deviceId;
    }

    public void Close(uint deviceId) => Check(_close(deviceId), "PassThruClose");

    public J2534Version ReadVersion(uint deviceId)
    {
        using var buffer = new Unmanaged(3 * TextBytes);
        Check(
            _readVersion(deviceId, buffer.Address, buffer.Address + TextBytes, buffer.Address + (2 * TextBytes)),
            "PassThruReadVersion");
        return new J2534Version(Text(buffer.Address), Text(buffer.Address + TextBytes), Text(buffer.Address + (2 * TextBytes)));

        static string Text(nint from)
        {
            var bytes = new byte[TextBytes];
            Marshal.Copy(from, bytes, 0, TextBytes);
            int end = Array.IndexOf(bytes, (byte)0);
            return Encoding.ASCII.GetString(bytes, 0, end < 0 ? TextBytes : end);
        }
    }

    public int? ReadBatteryVoltageMillivolts(uint deviceId)
    {
        using var output = new Unmanaged(sizeof(uint));
        int status = _ioctl(deviceId, ReadVbatt, 0, output.Address);
        if (status is NotSupported or InvalidIoctlValue or InvalidIoctlId)
        {
            return null;
        }

        Check(status, "READ_VBATT");
        return Marshal.ReadInt32(output.Address);
    }

    public uint Connect(uint deviceId, uint protocolId, uint flags, uint baudRate)
    {
        Check(_connect(deviceId, protocolId, flags, baudRate, out uint channelId), "PassThruConnect");
        return channelId;
    }

    public void Disconnect(uint channelId) => Check(_disconnect(channelId), "PassThruDisconnect");

    public void StartFlowControlFilter(uint channelId, J2534Message mask, J2534Message pattern, J2534Message flowControl)
    {
        using var first = new Unmanaged(mask);
        using var second = new Unmanaged(pattern);
        using var third = new Unmanaged(flowControl);
        Check(_filter(channelId, FlowControlFilter, first.Address, second.Address, third.Address, out _), "PassThruStartMsgFilter");
    }

    public void StartPassFilter(uint channelId, J2534Message mask, J2534Message pattern)
    {
        using var first = new Unmanaged(mask);
        using var second = new Unmanaged(pattern);
        Check(_filter(channelId, PassFilter, first.Address, second.Address, 0, out _), "PassThruStartMsgFilter");
    }

    public void ClearBuffers(uint channelId)
    {
        Check(_ioctl(channelId, ClearTxBuffer, 0, 0), "CLEAR_TX_BUFFER");
        Check(_ioctl(channelId, ClearRxBuffer, 0, 0), "CLEAR_RX_BUFFER");
    }

    public void WriteMessage(uint channelId, J2534Message message, int timeoutMs)
    {
        using var buffer = new Unmanaged(message);
        uint count = 1;
        Check(_write(channelId, buffer.Address, ref count, (uint)timeoutMs), "PassThruWriteMsgs");
    }

    public IReadOnlyList<J2534Message> ReadMessages(uint channelId, int maxMessages, int timeoutMs)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxMessages, 1);
        int size = Marshal.SizeOf<PassThruMessage>();
        using var buffer = new Unmanaged(size * maxMessages);
        uint count = (uint)maxMessages;
        int status = _read(channelId, buffer.Address, ref count, (uint)timeoutMs);

        // Both mean "no more came in time". What did arrive is still returned.
        if (status is not (J2534Exception.Timeout or J2534Exception.BufferEmpty))
        {
            Check(status, "PassThruReadMsgs");
        }

        var messages = new List<J2534Message>();
        for (int i = 0; i < Math.Min(count, maxMessages); i++)
        {
            var native = Marshal.PtrToStructure<PassThruMessage>(buffer.Address + (i * size));
            int length = (int)Math.Min(native.DataSize, DataBytes);
            messages.Add(new J2534Message(native.ProtocolId, native.TxFlags, ImmutableArray.Create(native.Data, 0, length))
            {
                RxStatus = native.RxStatus,
            });
        }

        return messages;
    }

    public void FiveBaudInit(uint channelId, byte targetAddress)
    {
        using var target = new Unmanaged(1);
        using var keys = new Unmanaged(2);
        using var input = new Unmanaged(Marshal.SizeOf<PassThruByteArray>());
        using var output = new Unmanaged(Marshal.SizeOf<PassThruByteArray>());
        Marshal.WriteByte(target.Address, targetAddress);
        Marshal.StructureToPtr(new PassThruByteArray { Count = 1, BytePointer = target.Address }, input.Address, fDeleteOld: false);
        Marshal.StructureToPtr(new PassThruByteArray { Count = 2, BytePointer = keys.Address }, output.Address, fDeleteOld: false);
        Check(_ioctl(channelId, FiveBaudInitIoctl, input.Address, output.Address), "FIVE_BAUD_INIT");
    }

    public void FastInit(uint channelId, J2534Message request)
    {
        using var input = new Unmanaged(request);
        using var output = new Unmanaged(Marshal.SizeOf<PassThruMessage>());
        Check(_ioctl(channelId, FastInitIoctl, input.Address, output.Address), "FAST_INIT");
    }

    public void Dispose()
    {
        Action? free = _free;
        _free = null;
        free?.Invoke();
    }

    private static void Check(int status, string call)
    {
        if (status != 0)
        {
            throw new J2534Exception(status, $"J2534 {call} failed with error {status}.");
        }
    }

    /// <summary>A zeroed block of memory the driver can use, freed afterwards.</summary>
    private sealed class Unmanaged : IDisposable
    {
        public Unmanaged(int bytes)
        {
            Address = Marshal.AllocHGlobal(bytes);
            Marshal.Copy(new byte[bytes], 0, Address, bytes);
        }

        public Unmanaged(J2534Message message)
            : this(Marshal.SizeOf<PassThruMessage>())
        {
            var data = new byte[DataBytes];
            message.Data.CopyTo(data);
            var native = new PassThruMessage
            {
                ProtocolId = message.ProtocolId,
                TxFlags = message.TxFlags,
                DataSize = (uint)message.Data.Length,
                Data = data,
            };
            Marshal.StructureToPtr(native, Address, fDeleteOld: false);
        }

        public nint Address { get; }

        public void Dispose() => Marshal.FreeHGlobal(Address);
    }
}
