using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire;

/// <param name="Record">What to save as ovl.uds.raw.v1.</param>
public sealed record EnhancedReadOutcome(EnhancedReadStatus Status, EnhancedDiagnosticRawEnvelopeV1 Record);
