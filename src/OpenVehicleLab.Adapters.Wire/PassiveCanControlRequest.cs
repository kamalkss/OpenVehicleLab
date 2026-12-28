using System.Buffers.Binary;
using OpenVehicleLab.Protocol.Integrity;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Closed OVL-CAPTURE-CONTROL-2 (12-byte LE + CRC-32C) request builders for passive listen-only CAN capture.
/// Exposes zero CAN TX or arbitrary payload commands.
/// </summary>
public static class PassiveCanControlRequest
{
    public const int FrameBytes = 12;

    public static byte BitrateToCode(int bitrateBps) => bitrateBps switch
    {
        125_000 => 1,
        250_000 => 2,
        500_000 => 3,
        1_000_000 => 4,
        _ => throw new ArgumentOutOfRangeException(
            nameof(bitrateBps),
            bitrateBps,
            "Supported CAN bitrates are 125000, 250000, 500000, and 1000000 bps."),
    };

    public static byte[] CreateStartPassiveCan(int bitrateBps, byte busId)
    {
        if (busId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(busId), busId, "BusId must be at least 1.");
        }

        return BuildFrame(opcode: 0x02, arg0: BitrateToCode(bitrateBps), arg1: busId);
    }

    public static byte[] CreateStopCapture() => BuildFrame(opcode: 0x03, arg0: 0, arg1: 0);

    public static byte[] CreateStatusPing() => BuildFrame(opcode: 0x04, arg0: 0, arg1: 0);

    private static byte[] BuildFrame(byte opcode, byte arg0, byte arg1)
    {
        byte[] frame = [0x4F, 0x56, 0x4C, 0x43, 0x02, opcode, arg0, arg1, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(8), Crc32C.Compute(frame.AsSpan(0, 8)));
        return frame;
    }
}
