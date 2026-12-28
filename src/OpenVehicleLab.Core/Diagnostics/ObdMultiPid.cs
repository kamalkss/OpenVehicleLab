using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>One value cut out of a reply that carried several, as the reply it would have been on its own.</summary>
public sealed record ObdBatchValue(byte ParameterId, ImmutableArray<byte> Payload);

/// <summary>
/// Cuts a service 01 reply that carries several values into one reply per value. The reply has no lengths in it, so
/// only values with one fixed, known length can be asked together.
/// </summary>
public static class ObdMultiPid
{
    public const int MaxParameters = 6;

    public static bool TryGetDataLength(byte pid, out int length)
    {
        length = pid switch
        {
            0x01 => 4,
            0x03 => 2,
            >= 0x14 and <= 0x1B => 2,
            (>= 0x24 and <= 0x2B) or (>= 0x34 and <= 0x3B) => 4,
            _ => ObdPidCatalog.TryGet(pid, out ObdPidDefinition? definition) && definition!.OtherByteLength is null
                ? definition.ExpectedByteLength : 0,
        };
        return length > 0;
    }

    /// <summary>
    /// False, with no values, unless the whole reply is a positive answer made only of asked values, each once and each
    /// complete. A module may leave values out.
    /// </summary>
    public static bool TrySplit(ReadOnlySpan<byte> reply, IReadOnlyList<byte> asked, out ImmutableArray<ObdBatchValue> values)
    {
        ArgumentNullException.ThrowIfNull(asked);
        values = [];
        if (reply.Length < 2 || reply[0] != 0x41)
        {
            return false;
        }

        var found = ImmutableArray.CreateBuilder<ObdBatchValue>(asked.Count);
        for (int at = 1; at < reply.Length;)
        {
            byte pid = reply[at];
            if (!asked.Contains(pid) || found.Any(v => v.ParameterId == pid)
                || !TryGetDataLength(pid, out int length) || at + 1 + length > reply.Length)
            {
                return false;
            }

            // Not a collection expression over a span: that would give Core a reference it must not have.
            byte[] single = new byte[2 + length];
            single[0] = 0x41;
            reply.Slice(at, 1 + length).CopyTo(single.AsSpan(1));
            found.Add(new ObdBatchValue(pid, ImmutableArray.Create(single)));
            at += 1 + length;
        }

        values = found.ToImmutable();
        return true;
    }
}
