using System.Collections.Immutable;
using System.Text;

namespace OpenVehicleLab.Core.Evidence;

internal static class DomainValidation
{
    internal static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true
    );

    public static TEnum ValidateDefinedEnum<TEnum>(TEnum value, string paramName)
        where TEnum : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                value,
                $"Invalid {typeof(TEnum).Name} value '{value}'."
            );
        }

        return value;
    }

    public static string ValidateIdentifier(string value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException(
                "Identifier must not be null, empty, or whitespace.",
                paramName
            );
        }

        int byteCount = StrictUtf8.GetByteCount(value);
        if (byteCount > EvidenceLimits.MaxIdentifierBytes)
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                byteCount,
                $"Identifier exceeds maximum length of {EvidenceLimits.MaxIdentifierBytes} UTF-8 bytes."
            );
        }

        if (!TryFindDisallowedIdentifierChar(value, out char disallowed))
        {
            return value;
        }

        throw new ArgumentException(
            $"Identifier '{value}' contains disallowed character '{disallowed}'. Allowed characters: [A-Za-z0-9._:/-].",
            paramName
        );
    }

    public static bool TryValidateIdentifier(string? value, out string? error)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            error = "Identifier must not be null, empty, or whitespace.";
            return false;
        }

        int byteCount;
        try
        {
            byteCount = StrictUtf8.GetByteCount(value);
        }
        catch (EncoderFallbackException)
        {
            error = "Identifier contains invalid UTF-16 surrogate data.";
            return false;
        }

        if (byteCount > EvidenceLimits.MaxIdentifierBytes)
        {
            error =
                $"Identifier exceeds maximum length of {EvidenceLimits.MaxIdentifierBytes} UTF-8 bytes.";
            return false;
        }

        if (TryFindDisallowedIdentifierChar(value, out char disallowed))
        {
            error =
                $"Identifier '{value}' contains disallowed character '{disallowed}'. Allowed characters: [A-Za-z0-9._:/-].";
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryFindDisallowedIdentifierChar(string value, out char disallowed)
    {
        foreach (char c in value)
        {
            bool allowed =
                (c >= 'a' && c <= 'z')
                || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9')
                || c is '.' or '_' or ':' or '/' or '-';
            if (!allowed)
            {
                disallowed = c;
                return true;
            }
        }

        disallowed = default;
        return false;
    }

    public static string? ValidateOptionalIdentifier(string? value, string paramName) =>
        value is null ? null : ValidateIdentifier(value, paramName);

    public static string ValidateText(string value, string paramName)
    {
        ArgumentNullException.ThrowIfNull(value, paramName);
        int byteCount = StrictUtf8.GetByteCount(value);
        if (byteCount > EvidenceLimits.MaxTextBytes)
        {
            throw new ArgumentOutOfRangeException(
                paramName,
                byteCount,
                $"Text exceeds maximum length of {EvidenceLimits.MaxTextBytes} UTF-8 bytes."
            );
        }

        return value;
    }

    public static string? ValidateOptionalText(string? value, string paramName) =>
        value is null ? null : ValidateText(value, paramName);
}
