using OpenVehicleLab.Protocol.Parsing;

namespace OpenVehicleLab.Protocol.Framing;

/// <summary>
/// Consistent Overhead Byte Stuffing (COBS) encoder and decoder operating over caller-owned spans.
/// </summary>
public static class CobsCodec
{
    public static WireParseStatus Encode(ReadOnlySpan<byte> input, Span<byte> output, out int bytesWritten)
    {
        bytesWritten = 0;
        if (output.Length == 0)
        {
            return WireParseStatus.BufferTooSmall;
        }

        int codeIndex = 0;
        int writeIndex = 1;
        byte code = 1;

        for (int i = 0; i < input.Length; i++)
        {
            byte b = input[i];
            if (b == 0x00)
            {
                output[codeIndex] = code;
                if (writeIndex >= output.Length)
                {
                    return WireParseStatus.BufferTooSmall;
                }

                codeIndex = writeIndex++;
                code = 1;
            }
            else
            {
                if (writeIndex >= output.Length)
                {
                    return WireParseStatus.BufferTooSmall;
                }

                output[writeIndex++] = b;
                code++;
                if (code == 0xFF)
                {
                    output[codeIndex] = code;
                    if (writeIndex >= output.Length)
                    {
                        return WireParseStatus.BufferTooSmall;
                    }

                    codeIndex = writeIndex++;
                    code = 1;
                }
            }
        }

        output[codeIndex] = code;
        bytesWritten = writeIndex;
        return WireParseStatus.Ok;
    }

    public static WireParseStatus Decode(ReadOnlySpan<byte> input, Span<byte> output, out int bytesWritten)
    {
        bytesWritten = 0;
        if (input.Length == 0)
        {
            return WireParseStatus.MalformedCobs;
        }

        int readIndex = 0;
        int writeIndex = 0;

        while (readIndex < input.Length)
        {
            byte code = input[readIndex++];
            if (code == 0x00)
            {
                return WireParseStatus.MalformedCobs;
            }

            int copyCount = code - 1;
            if (copyCount > input.Length - readIndex)
            {
                return WireParseStatus.MalformedCobs;
            }

            if (copyCount > output.Length - writeIndex)
            {
                return WireParseStatus.BufferTooSmall;
            }

            for (int i = 0; i < copyCount; i++)
            {
                byte b = input[readIndex++];
                if (b == 0x00)
                {
                    return WireParseStatus.MalformedCobs;
                }

                output[writeIndex++] = b;
            }

            if (code < 0xFF && readIndex < input.Length)
            {
                if (writeIndex >= output.Length)
                {
                    return WireParseStatus.BufferTooSmall;
                }

                output[writeIndex++] = 0x00;
            }
        }

        bytesWritten = writeIndex;
        return WireParseStatus.Ok;
    }
}
