using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

internal sealed class FailingWriter(string sessionId) : ISessionWriter
{
    private int _batches;
    public string SessionId { get; } = sessionId;
    public long CommittedCursor { get; private set; }

    public ValueTask MarkRecordingAsync(CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;

    public ValueTask<CommitReceipt> AppendBatchAsync(
        EvidenceBatch batch,
        CancellationToken cancellationToken
    )
    {
        if (batch.Records.Count == 0)
        {
            return ValueTask.FromResult(
                new CommitReceipt(
                    batch.ExpectedPreviousCursor,
                    batch.ExpectedPreviousCursor,
                    batch.ExpectedPreviousCursor,
                    0
                )
            );
        }

        _batches++;
        if (_batches == 1)
        {
            long last = batch.Records[^1].AppendIndex;
            CommittedCursor = last;
            return ValueTask.FromResult(
                new CommitReceipt(
                    batch.ExpectedPreviousCursor,
                    batch.Records[0].AppendIndex,
                    last,
                    batch.Records.Count
                )
            );
        }

        throw new IOException("Simulated disk full during second batch.");
    }

    public ValueTask FinalizeAsync(
        SessionFinalization finalization,
        CancellationToken cleanupToken
    ) => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
