using System.Buffers.Binary;

namespace OpenVehicleLab.Adapters.Wire;

public enum J2534Bitness
{
    /// <summary>The file is not a Windows program header this app knows.</summary>
    Unknown,
    X64,
    X86,

    /// <summary>There is no local file to read.</summary>
    Missing,
}

/// <summary>Reads which processor a DLL is for from its header. The DLL is never loaded or run.</summary>
public static class PeBitnessInspector
{
    private const int DosHeaderBytes = 0x40;
    private const int FarthestHeader = 1 << 20;

    public static J2534Bitness Inspect(Stream file)
    {
        ArgumentNullException.ThrowIfNull(file);
        Span<byte> dos = stackalloc byte[DosHeaderBytes];
        if (!TryRead(file, 0, dos) || !dos[..2].SequenceEqual("MZ"u8))
        {
            return J2534Bitness.Unknown;
        }

        int offset = BinaryPrimitives.ReadInt32LittleEndian(dos[0x3C..]);
        Span<byte> pe = stackalloc byte[6];
        if (offset is < DosHeaderBytes or > FarthestHeader || !TryRead(file, offset, pe) || !pe[..4].SequenceEqual("PE\0\0"u8))
        {
            return J2534Bitness.Unknown;
        }

        return BinaryPrimitives.ReadUInt16LittleEndian(pe[4..]) switch
        {
            0x8664 => J2534Bitness.X64,
            0x014C => J2534Bitness.X86,
            _ => J2534Bitness.Unknown,
        };
    }

    private static bool TryRead(Stream file, long offset, Span<byte> into)
    {
        if (offset + into.Length > file.Length)
        {
            return false;
        }

        file.Position = offset;
        return file.ReadAtLeast(into, into.Length, throwOnEndOfStream: false) == into.Length;
    }
}
