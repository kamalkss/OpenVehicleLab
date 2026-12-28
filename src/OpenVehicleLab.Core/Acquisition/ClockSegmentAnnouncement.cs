using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Acquisition;

public sealed record ClockSegmentAnnouncement : SourceEvent
{
    public ClockSegmentAnnouncement(ClockSegment segment)
    {
        ArgumentNullException.ThrowIfNull(segment);
        Segment = segment;
    }

    public ClockSegment Segment { get; }
}
