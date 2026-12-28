using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics.Dbc;

/// <summary>One signal value decoded from one recorded frame. It is derived from the recording and never changes it.</summary>
/// <param name="AppendIndex">Position of the frame in the recording.</param>
/// <param name="ClockSegmentId">Clock that <paramref name="TimestampTicks"/> belongs to. Ticks of different clocks must not be compared.</param>
/// <param name="EvidenceLevel">How far the meaning was checked: 0 reported, 1 reviewed, 2 observed, 3 cross-checked. Below 3 is unconfirmed.</param>
public sealed record DecodedBroadcastSample(
    long AppendIndex,
    int ClockSegmentId,
    long TimestampTicks,
    int BusId,
    uint CanId,
    bool IsExtended,
    string SignalName,
    Int128? RawInteger,
    decimal? PhysicalValue,
    string? EnumLabel,
    string Unit,
    SampleValidity Validity,
    bool OutOfDeclaredRange,
    int EvidenceLevel);
