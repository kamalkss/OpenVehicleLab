using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.HealthCheck;

/// <param name="ModuleId">The module's address as recorded.</param>
/// <param name="Role">What a module at this address usually is.</param>
/// <param name="Codes">Every fault code it reported, with its failure type and detail code where known.</param>
/// <param name="Summary">The status in words, with what was asked.</param>
/// <param name="DroppedOut">True when it answered and then stopped, whatever else the status says.</param>
public sealed record SystemHealthRow(
    string ModuleId,
    string Role,
    SystemHealthStatus Status,
    ImmutableArray<string> Codes,
    ImmutableArray<string> Findings,
    string Summary,
    bool DroppedOut);
