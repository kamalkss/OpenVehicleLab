namespace OpenVehicleLab.Core.Diagnostics.ObdOnUds;

/// <summary>
/// SAE J1979-2 (OBDonUDS): identifier 0xF4xx read by service 0x22 carries the same bytes as J1979 item xx. A saved reply
/// is decoded in the shape of a Service 01 reply, and the results keep the bytes the module really sent.
/// </summary>
public static class ObdOnUdsDidMapper
{
    public static bool IsObdIdentifier(ushort identifier) => identifier >> 8 == 0xF4;

    /// <summary>The Service 01 shape of a 62 F4 xx reply, or of a refusal to such a read. Nothing else is mapped.</summary>
    /// <param name="asked">The identifier that was asked for, when known.</param>
    /// <param name="askedPid">The item that was asked for, so that a reply about another one is not taken for it.</param>
    public static bool TryMap(ReadOnlySpan<byte> reply, ushort? asked, out byte[] serviceReply, out byte? askedPid)
    {
        serviceReply = [];
        askedPid = null;
        if (asked is { } identifier)
        {
            if (!IsObdIdentifier(identifier))
            {
                return false;
            }

            askedPid = (byte)identifier;
        }

        if (reply.Length >= 3 && reply[0] == 0x62 && reply[1] == 0xF4)
        {
            serviceReply = [0x41, .. reply[2..].ToArray()];
            return true;
        }

        if (asked is not null && reply.Length == 3 && reply[0] == 0x7F && reply[1] == 0x22)
        {
            serviceReply = [0x7F, 0x01, reply[2]];
            return true;
        }

        return false;
    }

    /// <summary>A reply as a Service 01 reply reads. Hex that is not an OBDonUDS reply is returned as it is.</summary>
    public static string ToServiceReplyHex(string recordedHex)
    {
        ArgumentNullException.ThrowIfNull(recordedHex);
        return recordedHex.StartsWith("62F4", StringComparison.Ordinal) ? string.Concat("41", recordedHex.AsSpan(4)) : recordedHex;
    }

    /// <summary>The reverse of <see cref="TryMap"/>, for hex decoded from a mapped reply.</summary>
    public static string ToRecordedHex(string serviceReplyHex)
    {
        ArgumentNullException.ThrowIfNull(serviceReplyHex);
        if (serviceReplyHex.StartsWith("7F01", StringComparison.Ordinal))
        {
            return string.Concat("7F22", serviceReplyHex.AsSpan(4));
        }

        return serviceReplyHex.StartsWith("41", StringComparison.Ordinal) ? string.Concat("62F4", serviceReplyHex.AsSpan(2)) : serviceReplyHex;
    }
}
