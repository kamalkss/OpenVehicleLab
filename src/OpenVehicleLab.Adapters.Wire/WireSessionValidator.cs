using System.Globalization;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Protocol.Framing;
using OpenVehicleLab.Protocol.Messages;
using OpenVehicleLab.Protocol.Parsing;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Stateful full-boot <c>OVL-WIRE-1</c> session validator.
/// Validates inter-frame relationships (handshake, single boot identity, contiguous transport and
/// observation sequences, non-decreasing checked ticks, cumulative DeviceStatus invariants,
/// device-reported loss preservation, and terminal completion) without duplicating codec validation.
/// </summary>
internal sealed class WireSessionValidator
{
    private const int ClockSegmentId = 1;
    private const string DeviceWireStage = "device-wire";
    private const string DeviceCanRingStage = "device-can-ring";
    private const string DeviceTwaiRxStage = "device-twai-rx";

    private readonly string _sourceId;
    private readonly EvidenceOrigin _expectedOrigin;
    private readonly ushort? _expectedBusId;
    private readonly bool _strictPassiveCanProfile;
    private int _state = (int)WireSessionState.AwaitingHello;
    private HelloMessage? _activeHello;
    private byte _activeProtocolMinor;
    private ulong? _activeBootId;
    private ulong _lastTransportSequence;
    private ulong _lastDeviceTicks;
    private ulong _observationCount;
    private bool _hasSeenStatus;
    private ulong _lastEmittedStatusCount;
    private uint _lastQueueHighWatermark;
    private bool _hasSeenHeartbeat;
    private ulong _lastHeartbeatEmittedCount;
    private ulong _lastHeartbeatRingDrops;
    private uint _lastHeartbeatTwaiRxMissed;
    private uint _lastHeartbeatTwaiRxOverrun;
    private uint _lastHeartbeatBusErrorCount;
    private uint _lastHeartbeatQueueHighWatermark;
    private bool _isStopping;
    private string? _lastFailureReason;

    public WireSessionValidator(
        string sourceId,
        EvidenceOrigin expectedOrigin = EvidenceOrigin.Synthetic,
        ushort? expectedBusId = null,
        bool strictPassiveCanProfile = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        _sourceId = sourceId;
        _expectedOrigin = expectedOrigin;
        _expectedBusId = expectedBusId;
        _strictPassiveCanProfile = strictPassiveCanProfile;
    }

    public WireSessionState State => (WireSessionState)Volatile.Read(ref _state);

    public PassiveBenchVerdict BenchVerdict
    {
        get
        {
            WireSessionState currentState = State;
            bool hasBusErrors = _lastHeartbeatBusErrorCount > 0;
            bool hasDrops = _lastHeartbeatRingDrops > 0 || _lastHeartbeatTwaiRxMissed > 0 || _lastHeartbeatTwaiRxOverrun > 0;
            bool completedCleanly = currentState is WireSessionState.Completed or WireSessionState.TerminalReceived;
            bool hasExperimentVeto = hasBusErrors || hasDrops || _lastFailureReason is not null || currentState is WireSessionState.Faulted or WireSessionState.Abandoned;
            bool passed = completedCleanly && !hasExperimentVeto;
            string? failureReason = _lastFailureReason ?? (hasBusErrors ? $"TWAI bus_error_count={_lastHeartbeatBusErrorCount}." : null);

            return new PassiveBenchVerdict(
                passed,
                hasExperimentVeto,
                hasBusErrors,
                _lastHeartbeatBusErrorCount,
                _lastHeartbeatRingDrops,
                _lastHeartbeatTwaiRxMissed,
                _lastHeartbeatTwaiRxOverrun,
                failureReason);
        }
    }

    public void MarkFaulted() => Volatile.Write(ref _state, (int)WireSessionState.Faulted);

    public void MarkAbandonedIfInProgress()
    {
        WireSessionState current = State;
        if (current is WireSessionState.AwaitingHello or WireSessionState.Receiving or WireSessionState.TerminalReceived)
        {
            Volatile.Write(ref _state, (int)WireSessionState.Abandoned);
        }
    }

    public SourceEvent? ProcessFrame(
        WireParseResult frame,
        out SourceAcquisitionException? deferredFault) =>
        ProcessFrame(frame, out _, out deferredFault);

    public SourceEvent? ProcessFrame(
        WireParseResult frame,
        out QualityEvent? secondaryQualityEvent,
        out SourceAcquisitionException? deferredFault)
    {
        ArgumentNullException.ThrowIfNull(frame);
        secondaryQualityEvent = null;
        deferredFault = null;

        if (frame.Status != WireParseStatus.Ok || frame.Message is null)
        {
            throw Fault(
                SourceFailureKind.ParserRejection,
                $"Wire parser reported frame error '{frame.Status}'.",
                hasUnknownTail: true,
                hasUnknownLoss: true);
        }

        WireSessionState currentState = State;
        if (currentState is WireSessionState.TerminalReceived or WireSessionState.Completed or WireSessionState.Faulted or WireSessionState.Abandoned)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                $"Unexpected wire message '{frame.Header.MessageType}' received while session is in state '{currentState}'.");
        }

        if (frame.Header.BootId == 0)
        {
            throw Fault(SourceFailureKind.SourceFault, "Wire frame carried zero boot_id.");
        }

        // Full-boot acquisition requires transport_seq starting at 1 and strictly contiguous without wraparound.
        if (_lastTransportSequence == 0)
        {
            if (frame.Header.TransportSequence != 1)
            {
                throw Fault(
                    SourceFailureKind.TransportInterruption,
                    $"Full-boot wire session requires initial transport_seq == 1, received {frame.Header.TransportSequence}.",
                    hasUnknownTail: true,
                    hasUnknownLoss: true);
            }
        }
        else if (_lastTransportSequence == ulong.MaxValue || frame.Header.TransportSequence != _lastTransportSequence + 1)
        {
            throw Fault(
                SourceFailureKind.TransportInterruption,
                $"Non-contiguous transport_seq ({_lastTransportSequence} -> {frame.Header.TransportSequence}); cannot guarantee loss-free transport.",
                hasUnknownTail: true,
                hasUnknownLoss: true);
        }

        _lastTransportSequence = frame.Header.TransportSequence;

        if (_activeBootId.HasValue && frame.Header.BootId != _activeBootId.Value)
        {
            throw Fault(
                SourceFailureKind.UnexpectedReset,
                $"Unexpected boot identity change from 0x{_activeBootId.Value:x16} to 0x{frame.Header.BootId:x16}; automatic re-arm is prohibited.",
                hasUnknownTail: true,
                hasUnknownLoss: true);
        }

        if (_activeHello is not null && frame.Header.DeviceTicks < _lastDeviceTicks)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                $"DeviceTicks moved backward from {_lastDeviceTicks} to {frame.Header.DeviceTicks} within boot 0x{_activeBootId!.Value:x16}.");
        }

        long checkedTicks;
        try
        {
            checkedTicks = checked((long)frame.Header.DeviceTicks);
        }
        catch (OverflowException ex)
        {
            MarkFaulted();
            throw new SourceAcquisitionException(
                SourceFailureKind.SourceFault,
                $"DeviceTicks value {frame.Header.DeviceTicks} exceeds Int64.MaxValue.",
                innerException: ex);
        }

        _lastDeviceTicks = frame.Header.DeviceTicks;

        return frame.Message switch
        {
            HelloMessage hello => HandleHello(hello, frame.Header.BootId, frame.Header.ProtocolMinor),
            SyntheticObservationMessage obs => HandleObservation(obs, checkedTicks),
            CanFrameObservationMessage can => HandleCanObservation(can, checkedTicks),
            ClockHeartbeatMessage hb => HandleClockHeartbeat(hb, checkedTicks, out secondaryQualityEvent, out deferredFault),
            DeviceStatusMessage status => HandleDeviceStatus(status, checkedTicks, out deferredFault),
            ErrorMessage err => throw Fault(
                SourceFailureKind.SourceFault,
                $"Device reported Error(code={err.ErrorCode}, detail={err.DetailCode}).",
                hasUnknownTail: true,
                hasUnknownLoss: true),
            _ => throw Fault(
                SourceFailureKind.SourceFault,
                $"Unsupported wire message type '{frame.Message.GetType().Name}'.")
        };
    }

    public void CompleteEndOfStream(WireStreamParser parser)
    {
        ArgumentNullException.ThrowIfNull(parser);

        if (parser.CompleteStream(out WireParseResult? eofResult) && eofResult is not null)
        {
            throw Fault(
                SourceFailureKind.UnknownTail,
                $"Wire stream ended with incomplete framing ({eofResult.Status}).",
                hasUnknownTail: true,
                hasUnknownLoss: true);
        }

        WireSessionState currentState = State;
        if (currentState != WireSessionState.TerminalReceived)
        {
            throw Fault(
                SourceFailureKind.MissingTerminal,
                $"Wire stream reached EOF in state '{currentState}' without verified DeviceStatus(TerminalComplete).",
                hasUnknownTail: true,
                hasUnknownLoss: true);
        }

        Volatile.Write(ref _state, (int)WireSessionState.Completed);
    }

    public void CompleteAtTerminalMessage(WireStreamParser parser)
    {
        ArgumentNullException.ThrowIfNull(parser);

        if (parser.HasBufferedPartialFrame)
        {
            throw Fault(
                SourceFailureKind.UnknownTail,
                "Logical capture reached TerminalComplete with an incomplete trailing wire frame.",
                hasUnknownTail: true,
                hasUnknownLoss: true);
        }

        if (State != WireSessionState.TerminalReceived)
        {
            throw Fault(
                SourceFailureKind.MissingTerminal,
                $"Logical capture boundary was requested in state '{State}' without verified DeviceStatus(TerminalComplete).",
                hasUnknownTail: true,
                hasUnknownLoss: true);
        }

        Volatile.Write(ref _state, (int)WireSessionState.Completed);
    }

    public SourceAcquisitionException RejectBufferedPostTerminalBytes(int byteCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(byteCount);

        return Fault(
            SourceFailureKind.SourceFault,
            $"Read returned {byteCount} byte(s) after DeviceStatus(TerminalComplete); trailing data is not discarded.",
            hasUnknownTail: true,
            hasUnknownLoss: true);
    }

    private ClockSegmentAnnouncement HandleHello(HelloMessage hello, ulong bootId, byte protocolMinor)
    {
        if (_activeHello is not null)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                "Duplicate or conflicting Hello received within an active single-boot session.");
        }

        if (_strictPassiveCanProfile && protocolMinor != WireConstants.ProtocolMinorV11)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                $"Strict passive CAN profile requires OVL-WIRE-1 v1.1 (protocol_minor={WireConstants.ProtocolMinorV11}), received {protocolMinor}.");
        }

        byte expectedOriginTag = _expectedOrigin switch
        {
            EvidenceOrigin.Synthetic => WireConstants.OriginSynthetic,
            EvidenceOrigin.Physical => WireConstants.OriginPhysical,
            _ => throw Fault(SourceFailureKind.SourceFault, $"Unsupported expected origin '{_expectedOrigin}'.")
        };

        if (hello.OriginTag != expectedOriginTag)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                $"Hello origin_tag {hello.OriginTag} does not match expected origin '{_expectedOrigin}' ({expectedOriginTag}).");
        }

        ushort allowedCaps = protocolMinor == WireConstants.ProtocolMinor
            ? WireConstants.CapabilitySynthetic
            : (ushort)(WireConstants.CapabilitySynthetic | WireConstants.CapabilityPassiveCanListenOnly);
        if ((hello.CapabilityFlags & ~allowedCaps) != 0)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                $"Unsupported Hello capability_flags 0x{hello.CapabilityFlags:x4}.");
        }

        if ((_expectedOrigin == EvidenceOrigin.Physical || _strictPassiveCanProfile) &&
            (hello.CapabilityFlags & WireConstants.CapabilityPassiveCanListenOnly) == 0)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                $"Physical Hello capability_flags 0x{hello.CapabilityFlags:x4} is missing PassiveCanListenOnly flag.");
        }

        long checkedFreq;
        long? checkedRes;
        try
        {
            checkedFreq = checked((long)hello.TickFrequencyHz);
            checkedRes = hello.ResolutionTicks == 0 ? null : checked((long)hello.ResolutionTicks);
        }
        catch (OverflowException ex)
        {
            MarkFaulted();
            throw new SourceAcquisitionException(
                SourceFailureKind.SourceFault,
                "Hello clock metadata exceeds Int64.MaxValue.",
                innerException: ex);
        }

        _activeHello = hello;
        _activeProtocolMinor = protocolMinor;
        _activeBootId = bootId;
        Volatile.Write(ref _state, (int)WireSessionState.Receiving);

        return new ClockSegmentAnnouncement(new ClockSegment(
            segmentId: ClockSegmentId,
            sourceId: _sourceId,
            clockKind: "device-monotonic",
            tickFrequencyHz: checkedFreq,
            bootId: bootId.ToString("x16", CultureInfo.InvariantCulture),
            resolutionTicks: checkedRes));
    }

    private RawObservationEvent HandleObservation(SyntheticObservationMessage obs, long checkedTicks)
    {
        if (_activeHello is null)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                "SyntheticObservation received before Hello handshake.");
        }

        if (_isStopping)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                "SyntheticObservation received after DeviceStatus(Stopping).");
        }

        if (_observationCount == ulong.MaxValue || obs.ObservationSequence != _observationCount + 1)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                $"Non-contiguous observation_seq (expected {_observationCount + 1}, received {obs.ObservationSequence}) in full-boot synthetic session.",
                hasUnknownTail: true,
                hasUnknownLoss: true);
        }

        long checkedObsSeq;
        try
        {
            checkedObsSeq = checked((long)obs.ObservationSequence);
        }
        catch (OverflowException ex)
        {
            MarkFaulted();
            throw new SourceAcquisitionException(
                SourceFailureKind.SourceFault,
                $"ObservationSequence value {obs.ObservationSequence} exceeds Int64.MaxValue.",
                innerException: ex);
        }

        _observationCount++;

        return new RawObservationEvent(
            new ClockTimestamp(ClockSegmentId, checkedTicks),
            OwnedBytes.CopyFrom(SyntheticRawPayloadV1.FormatId, obs.RawPayload.AsSpan()),
            $"wire/ch/{obs.ChannelId}",
            checkedObsSeq);
    }

    private RawObservationEvent HandleCanObservation(CanFrameObservationMessage can, long checkedTicks)
    {
        if (_activeHello is null)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                "CanFrameObservation received before Hello handshake.");
        }

        if (_activeProtocolMinor < WireConstants.ProtocolMinorV11)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                "CanFrameObservation is prohibited under OVL-WIRE-1 v1.0 sessions.");
        }

        if (_isStopping)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                "CanFrameObservation received after DeviceStatus(Stopping).");
        }

        if (_expectedBusId.HasValue && can.BusId != _expectedBusId.Value)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                $"CanFrameObservation reported bus_id {can.BusId}, expected {_expectedBusId.Value}.",
                hasUnknownTail: true,
                hasUnknownLoss: true);
        }

        if (_observationCount == ulong.MaxValue || can.ObservationSequence != _observationCount + 1)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                $"Non-contiguous observation_seq (expected {_observationCount + 1}, received {can.ObservationSequence}) in CAN session.",
                hasUnknownTail: true,
                hasUnknownLoss: true);
        }

        long checkedObsSeq;
        try
        {
            checkedObsSeq = checked((long)can.ObservationSequence);
        }
        catch (OverflowException ex)
        {
            MarkFaulted();
            throw new SourceAcquisitionException(
                SourceFailureKind.SourceFault,
                $"ObservationSequence value {can.ObservationSequence} exceeds Int64.MaxValue.",
                innerException: ex);
        }

        _observationCount++;

        var envelope = new CanRawEnvelopeV1(
            can.BusId,
            can.CanId,
            can.CanOptions.HasFlag(CanFrameOptions.ExtendedId),
            can.CanOptions.HasFlag(CanFrameOptions.RemoteTransmissionRequest),
            can.CanOptions.HasFlag(CanFrameOptions.ErrorFrame),
            can.Dlc,
            can.Data);

        string channelName = envelope.IsExtended
            ? $"can/bus/{can.BusId}/ext/{can.CanId:X8}"
            : $"can/bus/{can.BusId}/std/{can.CanId:X3}";

        return new RawObservationEvent(
            new ClockTimestamp(ClockSegmentId, checkedTicks),
            envelope.Encode(),
            channelName,
            checkedObsSeq);
    }

    private QualityEvent? HandleClockHeartbeat(
        ClockHeartbeatMessage hb,
        long checkedTicks,
        out QualityEvent? secondaryQualityEvent,
        out SourceAcquisitionException? deferredFault)
    {
        secondaryQualityEvent = null;
        deferredFault = null;

        if (_activeHello is null)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                "ClockHeartbeat received before Hello handshake.");
        }

        if (hb.EmittedObservations > _observationCount)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                $"ClockHeartbeat reported {hb.EmittedObservations} emitted observations, exceeding {_observationCount} received.",
                hasUnknownTail: true,
                hasUnknownLoss: true);
        }

        if (_hasSeenHeartbeat)
        {
            if (hb.EmittedObservations < _lastHeartbeatEmittedCount)
            {
                throw Fault(
                    SourceFailureKind.SourceFault,
                    $"ClockHeartbeat emitted_observations decreased from {_lastHeartbeatEmittedCount} to {hb.EmittedObservations}.");
            }

            if (hb.DroppedRingFrames < _lastHeartbeatRingDrops)
            {
                throw Fault(
                    SourceFailureKind.SourceFault,
                    $"ClockHeartbeat dropped_ring_frames decreased from {_lastHeartbeatRingDrops} to {hb.DroppedRingFrames}.");
            }

            if (hb.TwaiRxMissedCount < _lastHeartbeatTwaiRxMissed)
            {
                throw Fault(
                    SourceFailureKind.SourceFault,
                    $"ClockHeartbeat twai_rx_missed_count decreased from {_lastHeartbeatTwaiRxMissed} to {hb.TwaiRxMissedCount}.");
            }

            if (hb.TwaiRxOverrunCount < _lastHeartbeatTwaiRxOverrun)
            {
                throw Fault(
                    SourceFailureKind.SourceFault,
                    $"ClockHeartbeat twai_rx_overrun_count decreased from {_lastHeartbeatTwaiRxOverrun} to {hb.TwaiRxOverrunCount}.");
            }

            if (hb.TwaiBusErrorCount < _lastHeartbeatBusErrorCount)
            {
                throw Fault(
                    SourceFailureKind.SourceFault,
                    $"ClockHeartbeat twai_bus_error_count decreased from {_lastHeartbeatBusErrorCount} to {hb.TwaiBusErrorCount}.");
            }

            if (hb.QueueHighWatermark < _lastHeartbeatQueueHighWatermark)
            {
                throw Fault(
                    SourceFailureKind.SourceFault,
                    $"ClockHeartbeat queue_high_watermark decreased from {_lastHeartbeatQueueHighWatermark} to {hb.QueueHighWatermark}.");
            }
        }

        ulong ringDelta = hb.DroppedRingFrames - _lastHeartbeatRingDrops;
        ulong twaiMissedDelta = (ulong)hb.TwaiRxMissedCount - _lastHeartbeatTwaiRxMissed;
        ulong twaiOverrunDelta = (ulong)hb.TwaiRxOverrunCount - _lastHeartbeatTwaiRxOverrun;
        ulong twaiDelta = twaiMissedDelta + twaiOverrunDelta;
        ulong busErrorDelta = (ulong)hb.TwaiBusErrorCount - _lastHeartbeatBusErrorCount;

        _hasSeenHeartbeat = true;
        _lastHeartbeatEmittedCount = hb.EmittedObservations;
        _lastHeartbeatRingDrops = hb.DroppedRingFrames;
        _lastHeartbeatTwaiRxMissed = hb.TwaiRxMissedCount;
        _lastHeartbeatTwaiRxOverrun = hb.TwaiRxOverrunCount;
        _lastHeartbeatBusErrorCount = hb.TwaiBusErrorCount;
        _lastHeartbeatQueueHighWatermark = hb.QueueHighWatermark;

        QualityEvent? primary = ringDelta > 0
            ? new QualityEvent(
                new ClockTimestamp(ClockSegmentId, checkedTicks),
                QualityKind.QueueOverflow,
                DeviceCanRingStage,
                knownCount: ringDelta <= (ulong)long.MaxValue ? (long)ringDelta : null)
            : null;

        if (twaiDelta > 0)
        {
            var twaiEvent = new QualityEvent(
                new ClockTimestamp(ClockSegmentId, checkedTicks),
                QualityKind.QueueOverflow,
                DeviceTwaiRxStage,
                knownCount: twaiDelta <= (ulong)long.MaxValue ? (long)twaiDelta : null);

            if (primary is null)
            {
                primary = twaiEvent;
            }
            else
            {
                secondaryQualityEvent = twaiEvent;
            }
        }

        if (busErrorDelta > 0)
        {
            deferredFault = Fault(
                SourceFailureKind.SourceFault,
                $"TWAI bus_error_count increased by {busErrorDelta} (cumulative {hb.TwaiBusErrorCount}); experiment vetoed despite intact frame bytes.");
        }

        return primary;
    }

    private QualityEvent? HandleDeviceStatus(
        DeviceStatusMessage status,
        long checkedTicks,
        out SourceAcquisitionException? deferredFault)
    {
        deferredFault = null;

        if (_activeHello is null)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                "DeviceStatus received before Hello handshake.");
        }

        if (_hasSeenStatus)
        {
            if (status.EmittedObservations < _lastEmittedStatusCount)
            {
                throw Fault(
                    SourceFailureKind.SourceFault,
                    $"DeviceStatus emitted_observations decreased from {_lastEmittedStatusCount} to {status.EmittedObservations}.");
            }

            if (status.QueueHighWatermark < _lastQueueHighWatermark)
            {
                throw Fault(
                    SourceFailureKind.SourceFault,
                    $"DeviceStatus queue_high_watermark decreased from {_lastQueueHighWatermark} to {status.QueueHighWatermark}.");
            }

            if (_isStopping && status.DeviceState == WireDeviceState.Running)
            {
                throw Fault(
                    SourceFailureKind.SourceFault,
                    "DeviceStatus transitioned backward from Stopping to Running.");
            }
        }

        _hasSeenStatus = true;
        _lastEmittedStatusCount = status.EmittedObservations;
        _lastQueueHighWatermark = status.QueueHighWatermark;

        ulong alreadyReported = _lastHeartbeatRingDrops + _lastHeartbeatTwaiRxMissed + _lastHeartbeatTwaiRxOverrun;

        if (status.DeviceState == WireDeviceState.TerminalComplete && _strictPassiveCanProfile)
        {
            if (!_hasSeenHeartbeat)
            {
                throw Fault(
                    SourceFailureKind.SourceFault,
                    "Strict passive CAN profile requires closing ClockHeartbeat telemetry before DeviceStatus(TerminalComplete).",
                    hasUnknownTail: true,
                    hasUnknownLoss: true);
            }

            if (_lastHeartbeatEmittedCount != status.EmittedObservations)
            {
                throw Fault(
                    SourceFailureKind.SourceFault,
                    $"Closing ClockHeartbeat emitted_observations ({_lastHeartbeatEmittedCount}) does not match DeviceStatus(TerminalComplete) ({status.EmittedObservations}).",
                    hasUnknownTail: true,
                    hasUnknownLoss: true);
            }

            if (_lastHeartbeatQueueHighWatermark != status.QueueHighWatermark)
            {
                throw Fault(
                    SourceFailureKind.SourceFault,
                    $"Closing ClockHeartbeat queue_high_watermark ({_lastHeartbeatQueueHighWatermark}) does not match DeviceStatus(TerminalComplete) ({status.QueueHighWatermark}).",
                    hasUnknownTail: true,
                    hasUnknownLoss: true);
            }

            if (status.DroppedObservations != alreadyReported)
            {
                throw Fault(
                    SourceFailureKind.SourceFault,
                    $"Closing ClockHeartbeat drop total ({alreadyReported}) does not match DeviceStatus(TerminalComplete) dropped_observations ({status.DroppedObservations}).",
                    hasUnknownTail: true,
                    hasUnknownLoss: true);
            }

            if (_lastHeartbeatBusErrorCount > 0)
            {
                throw Fault(
                    SourceFailureKind.SourceFault,
                    $"TWAI bus_error_count is {_lastHeartbeatBusErrorCount}; experiment vetoed despite intact frame bytes.");
            }
        }

        if (status.DroppedObservations > 0)
        {
            ulong remainingUnreported = status.DroppedObservations > alreadyReported
                ? status.DroppedObservations - alreadyReported
                : 0UL;

            bool representable = remainingUnreported <= (ulong)long.MaxValue;
            bool emittedMismatch =
                status.EmittedObservations > _observationCount
                || (status.DeviceState == WireDeviceState.TerminalComplete
                    && status.EmittedObservations != _observationCount);
            QualityEvent? qualityEvent = remainingUnreported > 0
                ? new QualityEvent(
                    new ClockTimestamp(ClockSegmentId, checkedTicks),
                    QualityKind.QueueOverflow,
                    DeviceWireStage,
                    knownCount: representable ? (long)remainingUnreported : null)
                : null;

            string lossMessage = $"DeviceStatus reported {status.DroppedObservations} dropped observations; stream cannot be treated as complete.";
            _lastFailureReason = lossMessage;
            MarkFaulted();
            deferredFault = new SourceAcquisitionException(
                SourceFailureKind.ReportedLoss,
                lossMessage,
                hasUnknownTail: status.DeviceState != WireDeviceState.TerminalComplete || emittedMismatch,
                hasUnknownLoss: !representable || emittedMismatch);
            return qualityEvent;
        }

        if (status.DeviceState == WireDeviceState.Faulted)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                "DeviceStatus reported Faulted state.",
                hasUnknownTail: true,
                hasUnknownLoss: true);
        }

        if (status.EmittedObservations > _observationCount)
        {
            throw Fault(
                SourceFailureKind.SourceFault,
                $"DeviceStatus reported {status.EmittedObservations} emitted observations, exceeding {_observationCount} received.",
                hasUnknownTail: true,
                hasUnknownLoss: true);
        }

        if (status.DeviceState == WireDeviceState.Stopping)
        {
            _isStopping = true;
            return null;
        }

        if (status.DeviceState == WireDeviceState.TerminalComplete)
        {
            if (status.EmittedObservations != _observationCount)
            {
                throw Fault(
                    SourceFailureKind.SourceFault,
                    $"DeviceStatus(TerminalComplete) reported {status.EmittedObservations} emitted observations, but {_observationCount} were received.",
                    hasUnknownTail: true,
                    hasUnknownLoss: true);
            }

            Volatile.Write(ref _state, (int)WireSessionState.TerminalReceived);
        }

        return null;
    }

    private SourceAcquisitionException Fault(
        SourceFailureKind kind,
        string message,
        bool hasUnknownTail = false,
        bool hasUnknownLoss = false)
    {
        _lastFailureReason = message;
        MarkFaulted();
        return new SourceAcquisitionException(kind, message, hasUnknownTail, hasUnknownLoss);
    }
}
