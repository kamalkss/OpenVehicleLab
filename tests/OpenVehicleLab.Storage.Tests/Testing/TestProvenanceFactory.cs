using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Storage.Tests;

internal static class TestProvenanceFactory
{
    public static Provenance CreateSynthetic(string scenarioId = "edge-case") =>
        new(
            EvidenceOrigin.Synthetic,
            AcquisitionMethod.Generator,
            ProvenanceVerification.SyntheticDeclared,
            "ovl-sim",
            "1.0.0",
            "ovl-sim",
            "1.0.0",
            scenarioId,
            "1.0",
            null,
            123UL
        );
}
