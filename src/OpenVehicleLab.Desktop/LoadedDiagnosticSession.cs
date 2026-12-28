using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Desktop;

/// <summary>Snapshot and offline investigation output for an open workspace session.</summary>
public sealed record LoadedDiagnosticSession(
    string WorkspaceRoot,
    string SessionId,
    SessionInspectionSnapshot? Snapshot,
    DiagnosticInvestigationReport Report);
