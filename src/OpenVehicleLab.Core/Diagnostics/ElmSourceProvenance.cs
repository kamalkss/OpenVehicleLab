using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Where ELM/STN exchanges came from. Required by <see cref="ElmAcquisitionSession"/> so no path can
/// record adapter data without stating its origin. Only the reviewed combinations below are accepted.
/// </summary>
public sealed record ElmSourceProvenance
{
    private ElmSourceProvenance(EvidenceOrigin origin, AcquisitionMethod method, ProvenanceVerification verification)
    {
        Origin = origin;
        Method = method;
        Verification = verification;
    }

    public EvidenceOrigin Origin { get; }
    public AcquisitionMethod Method { get; }
    public ProvenanceVerification Verification { get; }

    /// <summary>True only for the software simulator. Its recordings are never treated as vehicle evidence.</summary>
    public bool IsSynthetic => Origin == EvidenceOrigin.Synthetic;

    /// <summary>Software simulator: synthetic origin, generator method, declared verification.</summary>
    public static ElmSourceProvenance Simulator { get; } =
        new(EvidenceOrigin.Synthetic, AcquisitionMethod.Generator, ProvenanceVerification.SyntheticDeclared);

    /// <summary>
    /// A real adapter on a real connection. Verification starts as <see cref="ProvenanceVerification.Unverified"/>;
    /// nothing in the code may raise it to <see cref="ProvenanceVerification.Verified"/> yet.
    /// </summary>
    public static ElmSourceProvenance LiveAdapter { get; } =
        new(EvidenceOrigin.Physical, AcquisitionMethod.LiveAdapter, ProvenanceVerification.Unverified);
}
