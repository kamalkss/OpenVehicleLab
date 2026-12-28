using System.Buffers.Binary;
using OpenVehicleLab.Protocol.Integrity;

namespace OpenVehicleLab.Cli.Commands;

internal static class SyntheticControlRequest
{
    internal static byte[] CreateStartCapture()
    {
        byte[] frame = [0x4F, 0x56, 0x4C, 0x43, 0x01, 0x01, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(6), Crc32C.Compute(frame.AsSpan(0, 6)));
        return frame;
    }
}
