using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Acquisition;

/// <summary>
/// Canonical, session-scoped identity for a single live measurement channel in AcquisitionMonitor.
/// Combines acquisition context, approved operation, signal identifier, and normalized responding ECU
/// so distinct sessions, ECUs (e.g. 7E8 vs 7E9), and anonymous responders never merge.
/// </summary>
public sealed record MeasurementChannelKey
{
    /// <summary>Explicit responder label used when an observation omits or blanks out SourceEcu.</summary>
    public const string UnknownResponder = ResponderId.UnknownValue;

    /// <summary>Initializes a new <see cref="MeasurementChannelKey"/> with normalized identity fields.</summary>
    public MeasurementChannelKey(
        string acquisitionContext,
        byte? service,
        byte? parameterId,
        string operationId,
        string signalId,
        string? responderEcu)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(acquisitionContext);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(signalId);

        AcquisitionContext = acquisitionContext.Trim();
        Service = service;
        ParameterId = parameterId;
        OperationId = operationId.Trim();
        SignalId = signalId.Trim();
        ResponderEcu = NormalizeResponderEcu(responderEcu);
    }

    /// <summary>Session or acquisition run discriminator preventing cross-run state bleed.</summary>
    public string AcquisitionContext { get; }

    /// <summary>OBD-II / diagnostic service identifier (for example <c>0x01</c>).</summary>
    public byte? Service { get; }

    /// <summary>OBD-II parameter identifier when applicable (for example <c>0x0C</c>).</summary>
    public byte? ParameterId { get; }

    /// <summary>Allowlisted <see cref="ElmApprovedOperation.OperationId"/>.</summary>
    public string OperationId { get; }

    /// <summary>Resolved canonical signal identifier (for example <c>obd.engine_speed</c>).</summary>
    public string SignalId { get; }

    /// <summary>Normalized responding ECU identifier, or <see cref="UnknownResponder"/> when absent.</summary>
    public string ResponderEcu { get; }

    /// <summary>True when the observation did not identify a concrete responding ECU.</summary>
    public bool IsUnknownResponder => string.Equals(ResponderEcu, UnknownResponder, StringComparison.Ordinal);

    /// <summary>Normalized <see cref="ResponderId"/> for this channel key.</summary>
    public ResponderId Responder => new(ResponderEcu);

    /// <summary>Projects this key to a session-independent <see cref="SignalChannelId"/>.</summary>
    public SignalChannelId ToSignalChannelId() => new(Service ?? 0, ParameterId, SignalId, Responder);

    /// <summary>Creates a <see cref="MeasurementChannelKey"/> from a <see cref="SignalChannelId"/>.</summary>
    public static MeasurementChannelKey FromSignalChannelId(
        SignalChannelId signalChannelId,
        string operationId,
        string acquisitionContext) =>
        new(
            acquisitionContext,
            signalChannelId.Service,
            signalChannelId.Parameter,
            operationId,
            signalChannelId.SignalId,
            signalChannelId.Responder.Value);

    /// <summary>Human-readable channel identity label combining signal and responder ECU.</summary>
    public string DisplayLabel => $"{SignalId} [{ResponderEcu}]";

    /// <summary>Normalizes a raw ECU identifier, mapping null or whitespace to <see cref="UnknownResponder"/>.</summary>
    public static string NormalizeResponderEcu(string? responderEcu) => new ResponderId(responderEcu).Value;

    /// <summary>Resolves a stable canonical signal ID from an approved operation and optional decoded signal ID.</summary>
    public static string ResolveSignalId(ElmApprovedOperation operation, string? signalIdOverride = null)
    {
        ArgumentNullException.ThrowIfNull(operation);

        if (!string.IsNullOrWhiteSpace(signalIdOverride))
        {
            return signalIdOverride.Trim();
        }

        return operation.ExpectedParameterId is byte pid
            ? ObdPidDecoder.SignalIdForPid(pid)
            : operation.OperationId;
    }

    /// <summary>Creates a <see cref="MeasurementChannelKey"/> from an approved operation and responder ECU.</summary>
    public static MeasurementChannelKey FromOperation(
        ElmApprovedOperation operation,
        string? responderEcu,
        string acquisitionContext,
        string? signalIdOverride = null)
    {
        ArgumentNullException.ThrowIfNull(operation);

        return new MeasurementChannelKey(
            acquisitionContext,
            operation.ExpectedService,
            operation.ExpectedParameterId,
            operation.OperationId,
            ResolveSignalId(operation, signalIdOverride),
            responderEcu);
    }

    /// <summary>Creates a <see cref="MeasurementChannelKey"/> directly from a live acquisition observation.</summary>
    public static MeasurementChannelKey FromObservation(
        ElmAcquisitionObservation observation,
        string acquisitionContext)
    {
        ArgumentNullException.ThrowIfNull(observation);

        return FromOperation(
            observation.Operation,
            observation.SourceEcu,
            acquisitionContext,
            observation.Measurement?.SignalId);
    }

    /// <summary>Returns a copy of this key scoped to a different responder ECU.</summary>
    public MeasurementChannelKey WithResponderEcu(string? responderEcu) =>
        new(AcquisitionContext, Service, ParameterId, OperationId, SignalId, responderEcu);

    /// <summary>Returns a copy of this key scoped to a different acquisition context.</summary>
    public MeasurementChannelKey WithAcquisitionContext(string acquisitionContext) =>
        new(acquisitionContext, Service, ParameterId, OperationId, SignalId, ResponderEcu);

    /// <inheritdoc />
    public bool Equals(MeasurementChannelKey? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        return Service == other.Service
            && ParameterId == other.ParameterId
            && string.Equals(AcquisitionContext, other.AcquisitionContext, StringComparison.Ordinal)
            && string.Equals(OperationId, other.OperationId, StringComparison.Ordinal)
            && string.Equals(SignalId, other.SignalId, StringComparison.Ordinal)
            && string.Equals(ResponderEcu, other.ResponderEcu, StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(AcquisitionContext, StringComparer.Ordinal);
        hash.Add(Service);
        hash.Add(ParameterId);
        hash.Add(OperationId, StringComparer.Ordinal);
        hash.Add(SignalId, StringComparer.Ordinal);
        hash.Add(ResponderEcu, StringComparer.OrdinalIgnoreCase);
        return hash.ToHashCode();
    }

    /// <inheritdoc />
    public override string ToString() => $"{AcquisitionContext}:{OperationId}:{SignalId}@{ResponderEcu}";
}
