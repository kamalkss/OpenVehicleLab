using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Baselines;

/// <summary>One reading, or one calculated value with the readings it came from.</summary>
internal sealed record RegimeSample(decimal Value, ImmutableArray<DiagnosticEvidenceReference> Evidence);
