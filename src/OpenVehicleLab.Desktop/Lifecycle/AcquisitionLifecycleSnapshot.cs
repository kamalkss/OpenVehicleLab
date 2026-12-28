using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Desktop.Lifecycle;

/// <summary>
/// Immutable point-in-time snapshot of the window-owned acquisition lifecycle,
/// used to synchronize UI state on initial load, state changes, and tab re-attachment.
/// </summary>
public sealed record AcquisitionLifecycleSnapshot(
    AcquisitionLifecycleState State,
    ElmAcquisitionState AdapterState,
    long Generation,
    bool IsConnected,
    bool IsRecording,
    bool IsStopInProgress,
    bool IsUiAttached,
    string AdapterIdentity,
    string ProtocolDescription,
    ImmutableHashSet<byte> DiscoveredSupportedPids,
    ImmutableArray<ElmAcquisitionObservation> DiscoveryObservations,
    string? ActiveSessionId,
    string? ActiveWorkspaceRoot,
    RecordingResult? LastResult,
    string? LastError,
    long ObservationCount,
    DateTimeOffset? LastObservationUtc,
    ImmutableArray<ElmAcquisitionObservation> RecentObservations,
    ImmutableArray<string> CapturedDtcLabels);
