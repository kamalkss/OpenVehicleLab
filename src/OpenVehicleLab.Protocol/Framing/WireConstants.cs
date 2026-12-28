namespace OpenVehicleLab.Protocol.Framing;

/// <summary>
/// Normative OVL-WIRE-1 constants and bounded frame limits.
/// </summary>
public static class WireConstants
{
    public const byte ProtocolMajor = 1;
    public const byte ProtocolMinor = 0;
    public const byte ProtocolMinorV11 = 1;

    public const int HeaderBytes = 32;
    public const int CrcBytes = 4;
    public const int MinDecodedFrameBytes = HeaderBytes + CrcBytes; // 36
    public const int MaxPayloadBytes = 512;
    public const int MaxDecodedFrameBytes = HeaderBytes + MaxPayloadBytes + CrcBytes; // 548
    public const int MaxCobsEncodedBytes = 551;
    public const int MaxWireFrameBytes = 552;

    public const byte FrameDelimiter = 0x00;

    public const int HelloPayloadBytes = 20;
    public const int SyntheticObservationHeaderBytes = 12;
    public const int MaxSyntheticObservationRawBytes = MaxPayloadBytes - SyntheticObservationHeaderBytes; // 500
    public const int DeviceStatusPayloadBytes = 28;
    public const int ErrorPayloadBytes = 8;
    public const int CanFrameHeaderBytes = 16;
    public const int MaxCanClassicDataBytes = 8;
    public const int ClockHeartbeatPayloadBytes = 32;

    public const byte OriginSynthetic = 1;
    public const byte OriginPhysical = 2;
    public const ushort CapabilitySynthetic = 0x0001;
    public const ushort CapabilityPassiveCanListenOnly = 0x0002;
    public const byte FormatSyntheticRawV1 = 1;
    public const int SyntheticRawV1Bytes = 8;
}
