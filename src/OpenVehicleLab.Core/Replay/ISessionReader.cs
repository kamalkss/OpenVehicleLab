using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Core.Replay;

/// <summary>
/// Opens consistent read-only snapshots of finalized/recovered terminal sessions for replay and export.
/// </summary>
public interface ISessionReader
{
    ValueTask<ICommittedEvidenceReader> OpenTerminalSnapshotAsync(
        string sessionId,
        int readBatchSize = 256,
        CancellationToken cancellationToken = default
    );
}
