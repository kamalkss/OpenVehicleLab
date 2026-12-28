using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Storage.Sqlite;

internal sealed record SessionRow(
    string SessionId,
    string SchemaVersion,
    Provenance Provenance,
    DateTimeOffset CreatedUtc,
    RuntimeSessionState RuntimeState,
    OperationalOutcome? OperationalOutcome,
    CompletenessStatus Completeness,
    ImmutableArray<string> CompletenessReasons,
    long CommitCursor
);
