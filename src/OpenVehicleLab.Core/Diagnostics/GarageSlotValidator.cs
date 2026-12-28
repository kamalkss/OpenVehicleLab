namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// The local label that tells two cars of one model apart, such as "slot-1" or "blue-is250". It is the owner's own word
/// for the car: never a vehicle number.
/// </summary>
public static class GarageSlotValidator
{
    public const int MaxLength = 32;

    /// <summary>Why this label may not be used, or null when it may. No label is allowed.</summary>
    public static string? Problem(string? slotId)
    {
        if (slotId is null)
        {
            return null;
        }

        if (slotId.Length is 0 or > MaxLength || !slotId.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            return "A garage slot is 1 to 32 letters, digits, '-' or '_'.";
        }

        // Also with the dashes taken out, so that a number cannot be kept by splitting it.
        string joined = string.Concat(slotId.Split('-', '_'));
        return IsVinShaped(joined) || DiagnosticResearchLinkBuilder.SanitizeText(slotId) != slotId
            ? "A garage slot must not be a vehicle number."
            : null;
    }

    private static bool IsVinShaped(string text) =>
        text.Length == 17 && text.Any(char.IsAsciiDigit) && text.Any(char.IsAsciiLetter)
        && !text.Any(static c => char.ToUpperInvariant(c) is 'I' or 'O' or 'Q');
}
