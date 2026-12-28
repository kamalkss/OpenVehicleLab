using System.Collections.Immutable;
using System.Text;

namespace OpenVehicleLab.Core.Evidence;

public static class EvidenceLimits
{
    public const int MaxIdentifierBytes = 128;
    public const int MaxTextBytes = 1_024;
    public const int MaxRawPayloadBytes = 65_536;
    public const int DefaultMaxRecords = 100_000;
    public const long DefaultMaxTotalAdmittedBytes = 16_777_216;
    public const int DefaultMaxClockSegments = 1_024;
    public const int MaxCompletenessReasons = 64;
    public const sbyte MinScaleExponent = -18;
    public const sbyte MaxScaleExponent = 18;
}
