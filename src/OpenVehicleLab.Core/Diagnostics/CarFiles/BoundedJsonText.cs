using System.Text;

namespace OpenVehicleLab.Core.Diagnostics.CarFiles;

/// <summary>Reads a small text file that a person may have written. Errors never contain the folder.</summary>
internal static class BoundedJsonText
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string? Read(string filePath, int maxBytes, out string? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        byte[] buffer = new byte[maxBytes + 1];
        int length;
        try
        {
            using FileStream stream = File.OpenRead(filePath);
            length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = "The file could not be read.";
            return null;
        }

        if (length > maxBytes)
        {
            error = TooLarge(maxBytes);
            return null;
        }

        return Decode(buffer.AsSpan(0, length), out error);
    }

    public static string? Decode(ReadOnlySpan<byte> text, out string? error)
    {
        try
        {
            error = null;
            return StrictUtf8.GetString(text.StartsWith(Encoding.UTF8.Preamble) ? text[Encoding.UTF8.Preamble.Length..] : text);
        }
        catch (DecoderFallbackException)
        {
            error = "The file is not UTF-8 text.";
            return null;
        }
    }

    public static string TooLarge(int maxBytes) => $"The file is larger than {maxBytes / 1024} KiB.";
}
