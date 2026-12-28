using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.KeyMoments;

namespace OpenVehicleLab.Desktop.Replay;

/// <summary>A key moment as the list shows it.</summary>
internal sealed record KeyMomentRow(SessionKeyMoment Moment)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"{(Moment.Seconds is { } s ? $"{s:0.0} s   " : string.Empty)}{Moment.Title} (clock {Moment.ClockSegmentId})");
}
