using System.Buffers.Binary;
using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Doip;

/// <summary>
/// The limit on a diagnostic message over DoIP: a tester address of ours, one physical module, and a read.
/// <para>
/// The addresses of airbag and camera modules over DoIP differ per maker and are not known here. The numbers 0x0053,
/// 0x00B0 and 0x0780 are carried over from CAN as a precaution and do not prove that such a module is excluded.
/// </para>
/// </summary>
public static class DoipReadOnlyGuard
{
    public static bool IsTester(ushort address) => address is >= 0x0E00 and <= 0x0EFF;

    /// <summary>Why this message may not be sent, or null when it is a read that may.</summary>
    public static string? Refusal(ushort source, ushort target, ReadOnlySpan<byte> uds)
    {
        if (!IsTester(source))
        {
            return "The source is not a tester address (0x0E00 to 0x0EFF).";
        }

        // Physical module addresses only: 0x0001-0x0DFF and 0x1000-0x7FFF. The rest is reserved, testers or broadcast.
        if (target is not ((>= 0x0001 and <= 0x0DFF) or (>= 0x1000 and <= 0x7FFF)) or 0x0053 or 0x00B0 or 0x0780)
        {
            return "The target address is not one that may be asked.";
        }

        return EnhancedReadGuard.ServiceRefusal(uds);
    }

    /// <summary>The diagnostic message for an allowed read. Refused requests throw and are never framed.</summary>
    public static DoipFrame Request(ushort source, ushort target, ReadOnlySpan<byte> uds)
    {
        if (Refusal(source, target, uds) is { } refusal)
        {
            throw new InvalidOperationException(refusal);
        }

        byte[] payload = new byte[4 + uds.Length];
        BinaryPrimitives.WriteUInt16BigEndian(payload, source);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(2), target);
        uds.CopyTo(payload.AsSpan(4));
        return new DoipFrame(DoipPayloadType.DiagnosticMessage, ImmutableArray.Create<byte>(payload.AsSpan()));
    }
}
