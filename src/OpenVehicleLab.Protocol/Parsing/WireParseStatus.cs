namespace OpenVehicleLab.Protocol.Parsing;

public enum WireParseStatus : byte
{
    Ok = 0,
    BufferTooSmall = 1,
    FrameTooLarge = 2,
    MalformedCobs = 3,
    FrameTooShort = 4,
    LengthMismatch = 5,
    CrcMismatch = 6,
    UnsupportedVersion = 7,
    InvalidHeader = 8,
    InvalidMessageType = 9,
    InvalidPayload = 10,
    TruncatedFrame = 11
}
