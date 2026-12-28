using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Storage.Sqlite;

/// <summary>Enough about a recording to list it: where it says it came from, when it was made, and whether it was closed.</summary>
public sealed record RecordingLabel(string SessionId, Provenance Provenance, DateTimeOffset CreatedUtc, RuntimeSessionState State);
