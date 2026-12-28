using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Recording;

public interface ISessionWriter : IAsyncDisposable
{
    string SessionId { get; }

    long CommittedCursor { get; }

    ValueTask MarkRecordingAsync(CancellationToken cancellationToken);
    ValueTask<CommitReceipt> AppendBatchAsync(
        EvidenceBatch batch,
        CancellationToken cancellationToken
    );
    ValueTask FinalizeAsync(SessionFinalization finalization, CancellationToken cleanupToken);
}
