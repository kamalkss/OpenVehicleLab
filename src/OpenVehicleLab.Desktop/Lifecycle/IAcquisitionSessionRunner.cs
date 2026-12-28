using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Desktop.Lifecycle;

/// <summary>
/// Single-owner execution seam decoupling <see cref="AcquisitionLifecycleController"/>
/// from concrete ELM/STN adapter transport and SQLite recording orchestration.
/// </summary>
public interface IAcquisitionSessionRunner : IAsyncDisposable
{
    ElmAcquisitionState AdapterState { get; }

    bool IsConnected { get; }

    string AdapterIdentity { get; }

    string ProtocolDescription { get; }

    ImmutableHashSet<byte> DiscoveredSupportedPids { get; }

    ImmutableArray<ElmAcquisitionObservation> DiscoveryObservations { get; }

    string? LastError { get; }

    /// <summary>See <see cref="ElmObservationSource.OneTimeReadsLeft"/>. Null when nothing was recorded or it is not known.</summary>
    int? OneTimeReadsLeft => null;

    /// <summary>See <see cref="ElmAcquisitionSession.BatteryReading"/>.</summary>
    (double Volts, int Number)? BatteryReading => null;

    /// <summary>See <see cref="ElmAcquisitionSession.LinkNotes"/>.</summary>
    IReadOnlyList<string> LinkNotes => [];

    /// <summary>See <see cref="ElmObservationSource.MarkEvent"/>. False when nothing is being recorded.</summary>
    bool MarkEvent(EventBookmarkKind kind, string? note) => false;

    Task ConnectAsync(CancellationToken cancellationToken);

    Task DisconnectAsync(CancellationToken cancellationToken);

    Task<RecordingResult> RunRecordingAsync(
        IReadOnlyList<ElmApprovedOperation> polledOperations,
        string workspaceRoot,
        string sessionId,
        TimeSpan pollInterval,
        int maxCycles,
        RecordingOptions recordingOptions,
        Action<AcquisitionLifecycleState> onPhaseChanged,
        Action<ElmAcquisitionObservation> onObservation,
        CancellationToken cancellationToken);
}
