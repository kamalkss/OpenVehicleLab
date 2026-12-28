using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Replay;

namespace OpenVehicleLab.Core.Canonical;

internal sealed class CanonicalSink(IncrementalHash hasher, Stream? destination)
{
    public void WriteRaw(ReadOnlySpan<byte> data)
    {
        hasher.AppendData(data);
        destination?.Write(data);
    }

    public void WriteU8(byte value)
    {
        Span<byte> buf = stackalloc byte[1];
        buf[0] = value;
        WriteRaw(buf);
    }

    public void WriteI8(sbyte value) => WriteU8(unchecked((byte)value));

    public void WriteI32(int value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buf, value);
        WriteRaw(buf);
    }

    public void WriteU32(uint value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buf, value);
        WriteRaw(buf);
    }

    public void WriteI64(long value)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(buf, value);
        WriteRaw(buf);
    }

    public void WriteU64(ulong value)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(buf, value);
        WriteRaw(buf);
    }

    public void WriteLpUtf8(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        byte[] utf8 = DomainValidation.StrictUtf8.GetBytes(value);
        WriteU32(checked((uint)utf8.Length));
        WriteRaw(utf8);
    }

    public void WriteOptionalLpUtf8(string? value)
    {
        if (value is null)
        {
            WriteU8(0x00);
            return;
        }

        WriteU8(0x01);
        WriteLpUtf8(value);
    }

    public void WriteOptionalI64(long? value)
    {
        if (!value.HasValue)
        {
            WriteU8(0x00);
            return;
        }

        WriteU8(0x01);
        WriteI64(value.Value);
    }

    public void WriteOptionalU64(ulong? value)
    {
        if (!value.HasValue)
        {
            WriteU8(0x00);
            return;
        }

        WriteU8(0x01);
        WriteU64(value.Value);
    }

    public void WriteLpBytes(ReadOnlySpan<byte> payload)
    {
        WriteU32(checked((uint)payload.Length));
        WriteRaw(payload);
    }
}
