using System.Buffers.Binary;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Interpretation;

/// <summary>
/// Pure derived projection of a single committed evidence record under an explicitly versioned decoder.
/// Never mutates original evidence.
/// </summary>
public sealed record InterpretedRecord(
    long AppendIndex,
    ClockTimestamp Timestamp,
    InterpretationEntryTag EntryTag,
    string? SignalId,
    CapabilityAvailability Availability,
    SampleValidity Validity,
    string? Unit,
    FixedPointValue? Value,
    string? FailureReason,
    string DecoderId,
    string DecoderVersion,
    string DefinitionId,
    string DefinitionVersion
);
