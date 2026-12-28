using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Replay;

/// <summary>A marked moment as the jump list shows it.</summary>
internal sealed record BookmarkRow(SessionEventBookmark Mark)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"{(Mark.Seconds is { } s ? $"{s:0.0} s   " : string.Empty)}{Mark.Tag}{(Mark.Note is null ? string.Empty : $": {Mark.Note}")}");
}
