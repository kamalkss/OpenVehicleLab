using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Topology;

/// <summary>One module heard in a recording.</summary>
/// <param name="Role">What a module at this address usually is. It is not something the module said.</param>
/// <param name="IntermittentDropoutDetected">It answered, and then stopped while the questions went on.</param>
public sealed record BusModuleNode(
    string ModuleId,
    string Role,
    ImmutableArray<string> Protocols,
    int PositiveReplies,
    int NegativeReplies,
    int TimeoutOrMissingCount,
    bool IntermittentDropoutDetected,
    int DtcCount,
    ImmutableArray<string> CalibrationIds);
