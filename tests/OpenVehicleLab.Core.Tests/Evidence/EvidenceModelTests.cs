using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Tests.Evidence;

[TestFixture]
public sealed class EvidenceModelTests
{
    [Test]
    public void OwnedBytesDefensiveCopyPreventsCallerBufferMutation()
    {
        byte[] callerBuffer = [0x01, 0x02, 0x03];
        OwnedBytes owned = OwnedBytes.CopyFrom("ovl.synthetic.raw.v1", callerBuffer);
        callerBuffer[0] = 0xFF;
        callerBuffer[1] = 0xFF;
        callerBuffer[2] = 0xFF;
        Assert.That(owned.AsSpan().ToArray(), Is.EqualTo(new byte[] { 0x01, 0x02, 0x03 }));
    }

    [Test]
    public void OwnedBytesRejectsOversizedPayloadAndDefaultImmutableArray()
    {
        byte[] oversized = new byte[17];
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            OwnedBytes.CopyFrom("ovl.synthetic.raw.v1", oversized, maxBytes: 16)
        );
        Assert.Throws<ArgumentException>(() =>
            OwnedBytes.FromImmutable("ovl.synthetic.raw.v1", default(ImmutableArray<byte>))
        );
    }

    [Test]
    public void ProvenanceEnforcesOriginAndVerificationInvariants()
    {
        Assert.Throws<ArgumentException>(() =>
            new Provenance(
                EvidenceOrigin.Physical,
                AcquisitionMethod.FileImport,
                ProvenanceVerification.Verified,
                "file.importer",
                "1.0"
            )
        );
        Assert.Throws<ArgumentException>(() =>
            new Provenance(
                EvidenceOrigin.Unknown,
                AcquisitionMethod.LiveAdapter,
                ProvenanceVerification.Verified,
                "unknown.src",
                "1.0"
            )
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new Provenance(
                (EvidenceOrigin)99,
                AcquisitionMethod.Generator,
                ProvenanceVerification.SyntheticDeclared,
                "sim",
                "1.0"
            )
        );
        Assert.Throws<ArgumentException>(() =>
            new Provenance(
                EvidenceOrigin.Synthetic,
                AcquisitionMethod.Generator,
                ProvenanceVerification.SyntheticDeclared,
                "bad id with spaces",
                "1.0"
            )
        );
    }
}
