using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class ElmSourceProvenanceTests
{
    [Test]
    public void SimulatorProvenanceIsSyntheticAndDeclared()
    {
        Assert.That(ElmSourceProvenance.Simulator.Origin, Is.EqualTo(EvidenceOrigin.Synthetic));
        Assert.That(ElmSourceProvenance.Simulator.Method, Is.EqualTo(AcquisitionMethod.Generator));
        Assert.That(ElmSourceProvenance.Simulator.Verification, Is.EqualTo(ProvenanceVerification.SyntheticDeclared));
        Assert.That(ElmSourceProvenance.Simulator.IsSynthetic, Is.True);
    }

    [Test]
    public void LiveAdapterProvenanceIsPhysicalUnverifiedAndNeverSynthetic()
    {
        Assert.That(ElmSourceProvenance.LiveAdapter.Origin, Is.EqualTo(EvidenceOrigin.Physical));
        Assert.That(ElmSourceProvenance.LiveAdapter.Method, Is.EqualTo(AcquisitionMethod.LiveAdapter));
        Assert.That(ElmSourceProvenance.LiveAdapter.Verification, Is.EqualTo(ProvenanceVerification.Unverified));
        Assert.That(ElmSourceProvenance.LiveAdapter.IsSynthetic, Is.False);
    }

    [Test]
    public async Task LiveAdapterSessionDescriptorNeverClaimsSyntheticOrigin()
    {
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.LiveAdapter);
        await using var transport = new ScriptedElmTransport((cmd, _) =>
            cmd is "0100" or "0120" or "0140" ? "NO DATA\r>" : "OK\r>", chunkSize: 1000);
        await session.ConnectAsync(transport);
        await using ElmObservationSource source = session.CreateRecordingSource(
            [ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C")],
            TimeSpan.Zero,
            maxCycles: 1,
            onObservation: null);

        Assert.That(source.Descriptor.Provenance.Origin, Is.EqualTo(EvidenceOrigin.Physical));
        Assert.That(source.Descriptor.Provenance.AcquisitionMethod, Is.EqualTo(AcquisitionMethod.LiveAdapter));
        Assert.That(source.Descriptor.Provenance.Verification, Is.EqualTo(ProvenanceVerification.Unverified));
        Assert.That(source.Descriptor.Provenance.GeneratorId, Is.Null);
    }
}
