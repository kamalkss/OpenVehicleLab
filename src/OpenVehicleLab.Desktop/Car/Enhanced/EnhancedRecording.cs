using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>
/// Records the outcomes of one G4 reading as they come, so that what was read is saved even when the reading ends
/// early. It owns the link.
/// </summary>
internal sealed class EnhancedRecording(
    IEnhancedLink link, string scenarioId, Func<CancellationToken, IAsyncEnumerable<ImmutableArray<EnhancedReadOutcome>>> read) : IObservationSource
{
    private const string Id = "ovl.acquisition.module-scan";

    public SourceDescriptor Descriptor { get; } = new(
        new Provenance(
            ElmSourceProvenance.LiveAdapter.Origin,
            ElmSourceProvenance.LiveAdapter.Method,
            ElmSourceProvenance.LiveAdapter.Verification,
            Id,
            "1.0.0",
            generatorId: null,
            generatorVersion: null,
            scenarioId: scenarioId,
            scenarioVersion: "1.0",
            scenarioContentHash: null,
            seed: null),
        schemaVersion: "1.0",
        maxPayloadBytes: EvidenceLimits.MaxRawPayloadBytes,
        expectedObservationCount: null);

    /// <returns>The recording's name.</returns>
    public async Task<string> SaveAsync(string workspace)
    {
        string sessionId = Guid.CreateVersion7().ToString("N");
        await RecordingCoordinator.RecordAsync(this, new SqliteSessionStore(workspace), sessionId: sessionId, cancellationToken: CancellationToken.None);
        return sessionId;
    }

    public async IAsyncEnumerable<SourceEvent> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var clock = Stopwatch.StartNew();
        yield return new ClockSegmentAnnouncement(new ClockSegment(1, "module-scan", "host-monotonic", 1_000_000));
        long sequence = 0;
        await foreach (ImmutableArray<EnhancedReadOutcome> together in read(cancellationToken))
        {
            // Outcomes that come back together share one time, however long writing them takes. A trial's candidate
            // is paired with the standard value nearest in time, which must be the one read with it.
            var at = new ClockTimestamp(1, (long)clock.Elapsed.TotalMicroseconds);
            foreach (EnhancedReadOutcome outcome in together)
            {
                yield return new RawObservationEvent(at, outcome.Record.Encode(), "uds/raw/module-scan", ++sequence);
            }
        }
    }

    public ValueTask DisposeAsync() => link.DisposeAsync();
}
