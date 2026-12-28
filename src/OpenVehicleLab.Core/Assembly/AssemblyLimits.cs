using System.Collections.Immutable;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Assembly;

public sealed record AssemblyLimits(
    int MaxRecords = EvidenceLimits.DefaultMaxRecords,
    long MaxTotalAdmittedBytes = EvidenceLimits.DefaultMaxTotalAdmittedBytes,
    int MaxClockSegments = EvidenceLimits.DefaultMaxClockSegments
)
{
    public static AssemblyLimits Default { get; } = new();

    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(MaxRecords, 0, nameof(MaxRecords));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(
            MaxTotalAdmittedBytes,
            0,
            nameof(MaxTotalAdmittedBytes)
        );
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(
            MaxClockSegments,
            0,
            nameof(MaxClockSegments)
        );
    }
}
