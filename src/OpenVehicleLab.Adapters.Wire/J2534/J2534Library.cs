using System.Collections.Immutable;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>The SAE J2534-1 04.04 numbers this app uses, and no others.</summary>
public static class J2534Protocol
{
    public const uint Iso9141 = 3;
    public const uint Iso14230 = 4;
    public const uint Iso15765 = 6;

    /// <summary>Transmit flag: pad CAN frames to eight bytes.</summary>
    public const uint FramePad = 0x40;

    /// <summary>Transmit and filter flag: the first byte after the CAN address names the module (ISO 15765-2).</summary>
    public const uint ExtendedAddress = 0x80;

    /// <summary>Connect and transmit flag: 29-bit CAN addresses.</summary>
    public const uint Can29BitId = 0x100;
}

/// <param name="Data">For CAN protocols: four address bytes, then the request or reply. For K-line: three header bytes first.</param>
public sealed record J2534Message(uint ProtocolId, uint TxFlags, ImmutableArray<byte> Data)
{
    public uint RxStatus { get; init; }
}

public sealed record J2534Version(string Firmware, string Dll, string Api);

/// <summary>The interface's driver reported an error. <see cref="Code"/> is the J2534 error number.</summary>
public sealed class J2534Exception(int code, string message) : IOException(message)
{
    public const int DeviceNotConnected = 0x08;
    public const int Timeout = 0x09;
    public const int BufferEmpty = 0x10;
    public const int BufferFull = 0x11;
    public const int BufferOverflow = 0x12;

    public int Code { get; } = code;
}

/// <summary>
/// The only things the app can ask of a J2534 driver. Programming voltage, periodic messages, pin switching and free
/// I/O control calls are not here, so no code above can use them.
/// </summary>
public interface IJ2534Library : IDisposable
{
    uint Open();

    void Close(uint deviceId);

    J2534Version ReadVersion(uint deviceId);

    /// <summary>The voltage the interface measures, or null when it cannot.</summary>
    int? ReadBatteryVoltageMillivolts(uint deviceId);

    uint Connect(uint deviceId, uint protocolId, uint flags, uint baudRate);

    void Disconnect(uint channelId);

    void StartFlowControlFilter(uint channelId, J2534Message mask, J2534Message pattern, J2534Message flowControl);

    void StartPassFilter(uint channelId, J2534Message mask, J2534Message pattern);

    void ClearBuffers(uint channelId);

    void WriteMessage(uint channelId, J2534Message message, int timeoutMs);

    /// <summary>What arrived within the time. Empty when nothing did.</summary>
    IReadOnlyList<J2534Message> ReadMessages(uint channelId, int maxMessages, int timeoutMs);

    /// <summary>ISO 9141 and ISO 14230 wake-up at 5 baud.</summary>
    void FiveBaudInit(uint channelId, byte targetAddress);

    /// <summary>ISO 14230 fast wake-up.</summary>
    void FastInit(uint channelId, J2534Message request);
}

public interface IJ2534LibraryLoader
{
    IJ2534Library Load(string functionLibraryPath);
}
