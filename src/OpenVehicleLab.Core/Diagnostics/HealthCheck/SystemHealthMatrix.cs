using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.HealthCheck;

/// <summary>One row for each module heard in a recording, and the hints that link them.</summary>
public sealed record SystemHealthMatrix(
    ImmutableArray<SystemHealthRow> Rows, ImmutableArray<CrossEcuFaultLink> Links, string Notice);
