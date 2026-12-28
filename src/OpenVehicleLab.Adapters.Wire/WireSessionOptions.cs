using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Protocol.Framing;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Bounded resource, stream ownership, and provenance options for <see cref="WireObservationSource"/>.
/// </summary>
public sealed record WireSessionOptions
{
    public const int DefaultReadBufferBytes = 4096;
    public const int MaxAllowedReadBufferBytes = 65_536;

    /// <summary>Fixed byte-buffer size used for incremental <see cref="Stream.ReadAsync"/> calls.</summary>
    public int ReadBufferBytes { get; init; } = DefaultReadBufferBytes;

    /// <summary>Maximum OVL-WIRE-1 protocol minor version accepted for this session (0 = strict v1.0, 1 = v1.1 CAN + Heartbeat).</summary>
    public byte MaxProtocolMinor { get; init; } = WireConstants.ProtocolMinor;

    /// <summary>Expected evidence origin declared in wire Hello (Synthetic for v1.0 tests, Physical for G1 passive CAN).</summary>
    public required EvidenceOrigin ExpectedOrigin { get; init; }

    /// <summary>Optional expected logical CAN bus identifier (>= 1) enforced on all <c>CanFrameObservation</c> frames.</summary>
    public ushort? ExpectedBusId { get; init; }

    /// <summary>
    /// Enables strict passive CAN bench acceptance rules: requires v1.1 <c>Hello</c> with
    /// <see cref="WireConstants.CapabilityPassiveCanListenOnly"/>, closing <c>ClockHeartbeat</c> telemetry
    /// aligned with <c>DeviceStatus(TerminalComplete)</c>, and zero bus errors.
    /// </summary>
    public bool StrictPassiveCanProfile { get; init; }

    /// <summary>Provenance verification level recorded on the Core SourceDescriptor.</summary>
    public required ProvenanceVerification ProvenanceVerification { get; init; }

    /// <summary>
    /// Controls stream ownership: <c>false</c> (default) transfers ownership so <see cref="WireObservationSource.DisposeAsync"/>
    /// disposes the stream; <c>true</c> borrows the stream and leaves disposal to the caller.
    /// </summary>
    public bool LeaveStreamOpen { get; init; }

    /// <summary>
    /// Selects finite-stream EOF completion or logical capture completion at a validated terminal message.
    /// The latter cannot detect bytes that arrive after the terminal read has already returned.
    /// </summary>
    public WireCaptureCompletionPolicy CompletionPolicy { get; init; } = WireCaptureCompletionPolicy.RequireEndOfStream;

    /// <summary>How the declared synthetic bytes entered the host; generator for finite fixtures, live adapter for USB acquisition.</summary>
    public required AcquisitionMethod AcquisitionMethod { get; init; }

    public string SourceId { get; init; } = "ovl.adapter.wire.synthetic";
    public string SourceVersion { get; init; } = "1.0.0";
    public string GeneratorId { get; init; } = "ovl.wire.synthetic-producer";
    public string GeneratorVersion { get; init; } = "1.0";
    public string ScenarioId { get; init; } = "wire-synthetic-stream";
    public string ScenarioVersion { get; init; } = "1.0";
    public string? ScenarioContentHash { get; init; }
    public ulong? Seed { get; init; }
    public long? ExpectedObservationCount { get; init; }

    internal void Validate()
    {
        if (ReadBufferBytes <= 0 || ReadBufferBytes > MaxAllowedReadBufferBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ReadBufferBytes),
                ReadBufferBytes,
                $"ReadBufferBytes must be between 1 and {MaxAllowedReadBufferBytes}.");
        }

        if (ExpectedObservationCount is < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ExpectedObservationCount),
                ExpectedObservationCount,
                "ExpectedObservationCount must not be negative.");
        }

        if (!Enum.IsDefined(CompletionPolicy))
        {
            throw new ArgumentOutOfRangeException(nameof(CompletionPolicy), CompletionPolicy, "Unknown capture completion policy.");
        }

        if (!Enum.IsDefined(AcquisitionMethod))
        {
            throw new ArgumentOutOfRangeException(nameof(AcquisitionMethod), AcquisitionMethod, "Unknown acquisition method.");
        }

        if (MaxProtocolMinor > WireConstants.ProtocolMinorV11)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxProtocolMinor), MaxProtocolMinor, "Unsupported OVL-WIRE-1 minor version limit.");
        }

        if (ExpectedOrigin is not (EvidenceOrigin.Synthetic or EvidenceOrigin.Physical))
        {
            throw new ArgumentOutOfRangeException(nameof(ExpectedOrigin), ExpectedOrigin, "ExpectedOrigin must be Synthetic or Physical.");
        }

        if (ExpectedOrigin == EvidenceOrigin.Physical && MaxProtocolMinor < WireConstants.ProtocolMinorV11)
        {
            throw new ArgumentException("Physical origin requires MaxProtocolMinor >= 1 (OVL-WIRE-1 v1.1).", nameof(MaxProtocolMinor));
        }

        if (ExpectedBusId is 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ExpectedBusId),
                ExpectedBusId,
                "ExpectedBusId must be >= 1 when specified.");
        }

        if (StrictPassiveCanProfile)
        {
            if (MaxProtocolMinor < WireConstants.ProtocolMinorV11)
            {
                throw new ArgumentException(
                    "StrictPassiveCanProfile requires MaxProtocolMinor >= 1 (OVL-WIRE-1 v1.1).",
                    nameof(MaxProtocolMinor));
            }

            if (ExpectedOrigin != EvidenceOrigin.Physical)
            {
                throw new ArgumentException(
                    "StrictPassiveCanProfile requires ExpectedOrigin == EvidenceOrigin.Physical.",
                    nameof(ExpectedOrigin));
            }
        }

        if (!Enum.IsDefined(ProvenanceVerification))
        {
            throw new ArgumentOutOfRangeException(nameof(ProvenanceVerification), ProvenanceVerification, "Unknown provenance verification value.");
        }
    }
}
