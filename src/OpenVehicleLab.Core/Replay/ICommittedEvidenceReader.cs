using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Core.Replay;

/// <summary>
/// Single-use, read-only, bounded committed-evidence reader bound to a single consistent snapshot.
/// Records are enumerated strictly in ascending authoritative AppendIndex order (1..Header.CommitCursor).
/// </summary>
public interface ICommittedEvidenceReader : IAsyncDisposable
{
    EvidenceSnapshotHeader Header { get; }

    IAsyncEnumerable<AssembledRecord> ReadRecordsAsync(
        CancellationToken cancellationToken = default
    );
}
