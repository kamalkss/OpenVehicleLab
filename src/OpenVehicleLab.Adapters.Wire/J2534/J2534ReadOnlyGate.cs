using System.Buffers.Binary;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// The last check on the bytes before a J2534 driver is told to send them. It does not trust the text checks above it:
/// only an approved read, to every module at once, on a reviewed protocol, gets through.
/// </summary>
public static class J2534ReadOnlyGate
{
    public const uint FunctionalCan11 = 0x7DF;
    public const uint FunctionalCan29 = 0x18DB33F1;

    /// <summary>The longest request that fits in one CAN frame.</summary>
    private const int LongestRequest = 7;

    /// <exception cref="InvalidOperationException">The message is not an approved read.</exception>
    public static void RequireApproved(J2534Message message)
    {
        ArgumentNullException.ThrowIfNull(message);
        ReadOnlySpan<byte> data = message.Data.AsSpan();
        bool approved = message.ProtocolId switch
        {
            J2534Protocol.Iso15765 => data.Length > 4
                && (message.TxFlags, BinaryPrimitives.ReadUInt32BigEndian(data))
                    is (J2534Protocol.FramePad, FunctionalCan11) or (J2534Protocol.FramePad | J2534Protocol.Can29BitId, FunctionalCan29)
                && IsRead(data[4..], onCan: true),
            J2534Protocol.Iso9141 => message.TxFlags == 0 && data.Length > 3
                && data[..3].SequenceEqual<byte>([0x68, 0x6A, 0xF1])
                && IsRead(data[3..], onCan: false),
            J2534Protocol.Iso14230 => message.TxFlags == 0 && data.Length > 3
                && data[0] == (0xC0 | (data.Length - 3)) && data[1] == 0x33 && data[2] == 0xF1
                && IsRead(data[3..], onCan: false),
            _ => false,
        };
        if (!approved)
        {
            throw Refused();
        }
    }

    /// <summary>The one ISO 14230 fast wake-up request: StartCommunication to every module.</summary>
    /// <exception cref="InvalidOperationException">The message is anything else.</exception>
    public static void RequireApprovedFastInit(J2534Message message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message is not { ProtocolId: J2534Protocol.Iso14230, TxFlags: 0 }
            || !message.Data.AsSpan().SequenceEqual<byte>([0xC1, 0x33, 0xF1, 0x81]))
        {
            throw Refused();
        }
    }

    private static InvalidOperationException Refused() => new("Only approved read commands may be sent to the car.");

    private static bool IsRead(ReadOnlySpan<byte> request, bool onCan)
    {
        if (request.Length is 0 or > LongestRequest || request[0] is not (0x01 or 0x02 or 0x03 or 0x06 or 0x07 or 0x09 or 0x0A))
        {
            return false;
        }

        // A K-line fault-code reply is laid out differently from a CAN one, and the app cannot decode it yet.
        if (!onCan && request[0] is 0x03 or 0x07 or 0x0A)
        {
            return false;
        }

        string text = Convert.ToHexString(request);
        return (ElmOperationPolicy.TryGetApprovedByCommand(text, out ElmApprovedOperation? operation)
                && !operation!.IsAdapterConfig && string.Equals(operation.WireCommand, text, StringComparison.Ordinal))
            || (onCan && ElmOperationPolicy.IsBatchForm(text));
    }
}
