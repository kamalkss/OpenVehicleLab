using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Declarative, versioned SAE J1979 parameter definition.</summary>
public sealed record ObdPidDefinition(
    byte ParameterId,
    string SignalId,
    DiagnosticEntityKind EntityKind,
    int ExpectedByteLength,
    string Unit,
    string StandardReference,
    string ScalingDescription,
    bool IsExactFixedPoint,
    Func<ReadOnlySpan<byte>, FixedPointValue> DecodeValue)
{
    /// <summary>A second accepted length, for items that add bytes on engines with more banks.</summary>
    public int? OtherByteLength { get; init; }

    /// <summary>For items whose first byte says which values follow: whether this one is there.</summary>
    public Func<ReadOnlySpan<byte>, bool>? IsPresent { get; init; }
}
