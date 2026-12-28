using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Recording;

public sealed record SessionInitRequest(
    string SessionId,
    string SchemaVersion,
    Provenance Provenance,
    DateTimeOffset CreatedUtc,
    RecordingOptions Options
);
