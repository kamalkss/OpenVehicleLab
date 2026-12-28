using System.Text;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// A marked moment of a recording, saved as evidence of its own kind: it is no observation and nothing was read for it.
/// The bytes are: version 1, the kind, the length of the note, the note in UTF-8.
/// </summary>
public static class EventBookmarkRecord
{
    public const string FormatId = "ovl.event.bookmark.v1";
    public const string Channel = "session/bookmark";
    public const int MaxBookmarksPerSession = 256;
    public const int MaxNoteLength = 80;

    private const byte Version = 1;
    private const int HeaderBytes = 3;
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static OwnedBytes Encode(EventBookmarkKind kind, string? note = null)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind of bookmark.");
        }

        byte[] text = Strict.GetBytes(CleanNote(note) ?? string.Empty);
        byte[] bytes = new byte[HeaderBytes + text.Length];
        bytes[0] = Version;
        bytes[1] = (byte)kind;
        bytes[2] = (byte)text.Length;
        text.CopyTo(bytes, HeaderBytes);
        return OwnedBytes.CopyFrom(FormatId, bytes);
    }

    /// <summary>False for anything that <see cref="Encode"/> could not have written.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> stored, out EventBookmark? bookmark)
    {
        bookmark = null;
        if (stored.Length < HeaderBytes || stored[0] != Version || !Enum.IsDefined((EventBookmarkKind)stored[1])
            || stored[2] != stored.Length - HeaderBytes)
        {
            return false;
        }

        string note;
        try
        {
            note = Strict.GetString(stored[HeaderBytes..]);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        if (note.Length != 0 && note != CleanNote(note))
        {
            return false;
        }

        bookmark = new EventBookmark((EventBookmarkKind)stored[1], note.Length == 0 ? null : note);
        return true;
    }

    /// <summary>One line without control characters, at most <see cref="MaxNoteLength"/> long. Null when nothing is left.</summary>
    public static string? CleanNote(string? note)
    {
        if (note is null)
        {
            return null;
        }

        var kept = new StringBuilder(MaxNoteLength);
        foreach (Rune rune in note.EnumerateRunes())
        {
            if (Rune.IsControl(rune))
            {
                continue;
            }

            if (kept.Length + rune.Utf16SequenceLength > MaxNoteLength)
            {
                break;
            }

            kept.Append(rune.ToString());
        }

        string clean = kept.ToString().Trim();
        return clean.Length == 0 ? null : clean;
    }

    /// <summary>The words shown for a kind.</summary>
    public static string Tag(EventBookmarkKind kind) => kind switch
    {
        EventBookmarkKind.ManualMark => "Marked by hand",
        EventBookmarkKind.StumbleOrHesitation => "Stumble or hesitation",
        EventBookmarkKind.NoiseOrVibration => "Noise or vibration",
        EventBookmarkKind.SteadyCondition => "Steady condition",
        EventBookmarkKind.AutoDtcAppeared => "Fault code first seen",
        EventBookmarkKind.AutoMilChanged => "Warning light changed",
        _ => "Bookmark",
    };
}
