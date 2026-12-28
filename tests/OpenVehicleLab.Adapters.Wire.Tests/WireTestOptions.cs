using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>
/// Explicit synthetic-simulator options for tests that exercise the wire protocol without a device.
/// Every provenance field is stated here, so no test depends on a hidden default.
/// </summary>
internal static class WireTestOptions
{
    public static WireSessionOptions Synthetic { get; } = new()
    {
        ExpectedOrigin = EvidenceOrigin.Synthetic,
        ProvenanceVerification = ProvenanceVerification.SyntheticDeclared,
        AcquisitionMethod = AcquisitionMethod.Generator,
    };
}
