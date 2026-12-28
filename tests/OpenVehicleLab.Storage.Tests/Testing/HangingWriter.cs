using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

internal sealed class HangingWriter(string sessionId) : ISessionWriter
{
    public string SessionId { get; } = sessionId;
    public long CommittedCursor => 0;

    public ValueTask MarkRecordingAsync(CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    public async ValueTask<CommitReceipt> AppendBatchAsync(
        EvidenceBatch batch,
        CancellationToken cancellationToken
    )
    {
        await Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(false);
        return new CommitReceipt(0, 1, 1, 1);
    }

    public ValueTask FinalizeAsync(
        SessionFinalization finalization,
        CancellationToken cleanupToken
    ) => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
