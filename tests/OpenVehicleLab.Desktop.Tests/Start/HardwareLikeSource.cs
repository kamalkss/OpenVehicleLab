using System.Runtime.CompilerServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Desktop.Tests.Start;

/// <summary>Invented values with the label of a reading of a car, to test what the app does with such a recording.</summary>
internal sealed class HardwareLikeSource(SyntheticObdDiagnosticSource inner, string scenario, bool complete) : IObservationSource
{
    public SourceDescriptor Descriptor { get; } = new(
        new Provenance(EvidenceOrigin.Physical, AcquisitionMethod.LiveAdapter, ProvenanceVerification.Unverified, "test-adapter", "1", scenarioId: scenario),
        inner.Descriptor.SchemaVersion,
        inner.Descriptor.MaxPayloadBytes,
        complete ? inner.Descriptor.ExpectedObservationCount : inner.Descriptor.ExpectedObservationCount + 5);

    public async IAsyncEnumerable<SourceEvent> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (SourceEvent item in inner.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return item;
        }
    }

    public ValueTask DisposeAsync() => inner.DisposeAsync();
}
