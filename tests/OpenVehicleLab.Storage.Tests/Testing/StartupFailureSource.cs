using OpenVehicleLab.Core.Acquisition;

namespace OpenVehicleLab.Storage.Tests;

internal sealed class StartupFailureSource : IObservationSource
{
    public SourceDescriptor Descriptor { get; } = new(TestProvenanceFactory.CreateSynthetic("startup-failure"));

    public IAsyncEnumerable<SourceEvent> ReadAsync(CancellationToken cancellationToken = default) =>
        throw new IOException("Startup failed");

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
