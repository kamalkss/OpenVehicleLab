using System.Globalization;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Quality;

public enum QualityKind : byte
{
    KnownGap = 1,
    UnknownGap = 2,
    ClockReset = 3,
    DuplicateSequence = 4,
    QueueOverflow = 5,
}
