#include "ovl/firmware/passive_can_session.hpp"

#include <algorithm>
#include <cstring>

#include "ovl/wire_codec.hpp"

namespace ovl::firmware {

namespace {

std::uint64_t SaturateNonDecreasing(std::uint64_t candidate, std::uint64_t floor_value) noexcept {
    return candidate < floor_value ? floor_value : candidate;
}

class NoopPassiveCanDriver final : public IPassiveCanDriver {
public:
    bool InstallDriver() noexcept override { return true; }
    bool StartDriver() noexcept override { return true; }
    bool StartRxWorker() noexcept override { return true; }
    void StopAndUninstall() noexcept override {}
};

}  // namespace

void PassiveCanCaptureSession::Reset() noexcept {
    if (worker_unquiesced_) {
        // Never reset ring or re-arm while Core-1 RX worker may still be writing.
        return;
    }
    state_ = CaptureState::Idle;
    phase_ = PassiveSessionPhase::Idle;
    fault_reason_ = PassiveFaultReason::None;
    config_ = {};
    stats_ = {};
    last_twai_counters_ = {};
    ring_.Reset();
    batch_length_ = 0U;
    next_transport_seq_ = 1ULL;
    next_observation_seq_ = 1ULL;
    last_emitted_ticks_ = 0ULL;
    last_heartbeat_ticks_ = 0ULL;
    last_sink_progress_ticks_ = 0ULL;
    worker_unquiesced_ = false;
}

CaptureStatus PassiveCanCaptureSession::ReadMonotonicTicks(
    IMonotonicClock& clock,
    std::uint64_t& ticks_out) noexcept {
    std::uint64_t raw = 0ULL;
    if (!clock.TryReadTicks(raw)) {
        return CaptureStatus::ClockFailure;
    }
    if (raw > kMaxSignedClockTicks) {
        return CaptureStatus::ClockOverflow;
    }
    ticks_out = raw;
    return CaptureStatus::Ok;
}

void PassiveCanCaptureSession::RefreshRingTelemetry() noexcept {
    stats_.dropped_ring_frames = ring_.DroppedCount();
    const std::uint32_t hwm = ring_.HighWatermark();
    if (hwm > stats_.queue_high_watermark) {
        stats_.queue_high_watermark = hwm;
    }
}

CaptureStatus PassiveCanCaptureSession::FlushBatch(IByteSink& sink) noexcept {
    if (batch_length_ == 0U) {
        return CaptureStatus::Ok;
    }

    std::size_t offset = 0U;
    std::uint32_t zero_progress = 0U;
    while (offset < batch_length_) {
        const std::size_t remaining = batch_length_ - offset;
        const SinkWriteResult wr = sink.Write(batch_buffer_.data() + offset, remaining);
        if (wr.status != SinkWriteStatus::Ok || wr.bytes_written > remaining) {
            batch_length_ = 0U;
            return CaptureStatus::WriteFailure;
        }
        if (wr.bytes_written == 0U) {
            if (zero_progress >= config_.max_zero_progress_retries) {
                batch_length_ = 0U;
                return CaptureStatus::WriteStalled;
            }
            ++zero_progress;
            continue;
        }

        zero_progress = 0U;
        offset += wr.bytes_written;
        stats_.bytes_written += static_cast<std::uint64_t>(wr.bytes_written);
    }

    batch_length_ = 0U;
    return CaptureStatus::Ok;
}

CaptureStatus PassiveCanCaptureSession::QueueOrFlushFrame(
    const ovl::wire::FrameHeader& header,
    const std::uint8_t* payload,
    std::size_t payload_length,
    IByteSink& sink) noexcept {
    if (batch_length_ + ovl::wire::kMaxWireFrameBytes > batch_buffer_.size() ||
        batch_length_ >= config_.batch_flush_threshold_bytes) {
        const CaptureStatus flush_status = FlushBatch(sink);
        if (flush_status != CaptureStatus::Ok) {
            return flush_status;
        }
    }

    std::size_t wire_len = 0U;
    const ovl::wire::WireStatus enc_status = ovl::wire::EncodeWireFrame(
        header,
        payload,
        payload_length,
        batch_buffer_.data() + batch_length_,
        batch_buffer_.size() - batch_length_,
        wire_len);
    if (enc_status != ovl::wire::WireStatus::Ok) {
        return CaptureStatus::EncodeFailure;
    }

    batch_length_ += wire_len;
    ++stats_.frames_written;
    stats_.last_transport_seq = header.transport_seq;
    return CaptureStatus::Ok;
}

CaptureStatus PassiveCanCaptureSession::EmitErrorFrame(
    std::uint64_t ticks,
    std::uint16_t error_code,
    std::uint16_t detail_code,
    IByteSink& sink) noexcept {
    ovl::wire::ErrorPayload err{};
    err.error_code = error_code != 0U ? error_code : 1U;
    err.detail_code = detail_code;
    err.reserved = 0U;

    std::array<std::uint8_t, ovl::wire::kErrorPayloadBytes> err_buf{};
    std::size_t err_len = 0U;
    if (ovl::wire::EncodeErrorPayload(err, err_buf.data(), err_buf.size(), err_len) != ovl::wire::WireStatus::Ok) {
        return CaptureStatus::EncodeFailure;
    }

    ovl::wire::FrameHeader hdr{};
    hdr.protocol_major = ovl::wire::kProtocolMajor;
    hdr.protocol_minor = ovl::wire::kProtocolMinorV11;
    hdr.message_type = ovl::wire::MessageType::Error;
    hdr.boot_id = config_.boot_id != 0ULL ? config_.boot_id : 1ULL;
    hdr.transport_seq = next_transport_seq_++;
    hdr.device_ticks = SaturateNonDecreasing(ticks, last_emitted_ticks_);
    last_emitted_ticks_ = hdr.device_ticks;

    return QueueOrFlushFrame(hdr, err_buf.data(), err_len, sink);
}

CaptureStatus PassiveCanCaptureSession::EmitDeviceStatus(
    std::uint64_t boot_id,
    std::uint64_t ticks,
    ovl::wire::DeviceState device_state,
    IByteSink& sink,
    const TwaiErrorCounters& twai_counters,
    std::uint32_t extra_unrecovered_drops) noexcept {
    RefreshRingTelemetry();
    const std::uint64_t total_known_drops =
        stats_.dropped_ring_frames +
        static_cast<std::uint64_t>(twai_counters.rx_missed_count) +
        static_cast<std::uint64_t>(twai_counters.rx_overrun_count) +
        static_cast<std::uint64_t>(extra_unrecovered_drops);

    ovl::wire::DeviceStatusPayload st{};
    st.emitted_observations = stats_.observations_emitted;
    st.dropped_observations = total_known_drops;
    st.queue_high_watermark = stats_.queue_high_watermark;
    st.device_state = device_state;

    std::array<std::uint8_t, ovl::wire::kDeviceStatusPayloadBytes> st_buf{};
    std::size_t st_len = 0U;
    if (ovl::wire::EncodeDeviceStatusPayload(st, st_buf.data(), st_buf.size(), st_len) != ovl::wire::WireStatus::Ok) {
        return CaptureStatus::EncodeFailure;
    }

    ovl::wire::FrameHeader st_hdr{};
    st_hdr.protocol_major = ovl::wire::kProtocolMajor;
    st_hdr.protocol_minor = ovl::wire::kProtocolMinorV11;
    st_hdr.message_type = ovl::wire::MessageType::DeviceStatus;
    st_hdr.boot_id = boot_id != 0ULL ? boot_id : 1ULL;
    st_hdr.transport_seq = next_transport_seq_++;
    st_hdr.device_ticks = SaturateNonDecreasing(ticks, last_emitted_ticks_);
    last_emitted_ticks_ = st_hdr.device_ticks;

    return QueueOrFlushFrame(st_hdr, st_buf.data(), st_len, sink);
}

CaptureStatus PassiveCanCaptureSession::LatchRuntimeFault(
    PassiveFaultReason reason,
    std::uint16_t wire_error_code,
    std::uint16_t wire_detail_code,
    CaptureStatus status_to_return,
    IMonotonicClock& clock,
    IByteSink& sink,
    const TwaiErrorCounters& twai_counters,
    std::uint32_t extra_unrecovered_drops) noexcept {
    state_ = CaptureState::Faulted;
    phase_ = PassiveSessionPhase::Faulted;
    fault_reason_ = reason;

    std::uint64_t fault_ticks = last_emitted_ticks_;
    (void)ReadMonotonicTicks(clock, fault_ticks);
    if (wire_error_code != 0U) {
        (void)EmitErrorFrame(fault_ticks, wire_error_code, wire_detail_code, sink);
    }
    if (EmitDeviceStatus(
            config_.boot_id,
            fault_ticks,
            ovl::wire::DeviceState::Faulted,
            sink,
            twai_counters,
            extra_unrecovered_drops) == CaptureStatus::Ok) {
        (void)FlushBatch(sink);
    }
    return status_to_return;
}

void PassiveCanCaptureSession::LatchStartupFault(
    PassiveFaultReason reason,
    IMonotonicClock& clock,
    IByteSink& sink) noexcept {
    state_ = CaptureState::Faulted;
    phase_ = PassiveSessionPhase::Faulted;
    fault_reason_ = reason;

    std::uint64_t fault_ticks = last_emitted_ticks_;
    (void)ReadMonotonicTicks(clock, fault_ticks);
    if (EmitDeviceStatus(config_.boot_id, fault_ticks, ovl::wire::DeviceState::Faulted, sink, {}) == CaptureStatus::Ok) {
        (void)FlushBatch(sink);
    }
}

CaptureStatus PassiveCanCaptureSession::Start(
    const PassiveCanSessionConfig& config,
    IMonotonicClock& clock,
    IByteSink& sink) noexcept {
    NoopPassiveCanDriver noop_driver;
    return Start(config, clock, sink, noop_driver);
}

CaptureStatus PassiveCanCaptureSession::Start(
    const PassiveCanSessionConfig& config,
    IMonotonicClock& clock,
    IByteSink& sink,
    IPassiveCanDriver& driver) noexcept {
    if (phase_ != PassiveSessionPhase::Idle || state_ != CaptureState::Idle) {
        return CaptureStatus::AlreadyExecuted;
    }

    const std::uint64_t tick_freq = clock.TickFrequencyHz();
    const std::uint64_t tick_res = clock.ResolutionTicks();
    if (config.boot_id == 0ULL ||
        config.bus_id == 0U ||
        config.max_zero_progress_retries == 0U ||
        config.batch_flush_threshold_bytes == 0U ||
        config.batch_flush_threshold_bytes > kPassiveCanBatchBufferBytes ||
        config.pump_max_frames_per_call == 0U ||
        config.stop_drain_max_frames == 0U ||
        tick_freq == 0ULL ||
        tick_freq > kMaxSignedClockTicks ||
        tick_res > kMaxSignedClockTicks) {
        state_ = CaptureState::Faulted;
        phase_ = PassiveSessionPhase::Faulted;
        fault_reason_ = PassiveFaultReason::InvalidConfig;
        return CaptureStatus::InvalidConfig;
    }

    std::uint64_t start_ticks = 0ULL;
    const CaptureStatus clk_status = ReadMonotonicTicks(clock, start_ticks);
    if (clk_status != CaptureStatus::Ok) {
        state_ = CaptureState::Faulted;
        phase_ = PassiveSessionPhase::Faulted;
        fault_reason_ = PassiveFaultReason::ClockFailure;
        return clk_status;
    }

    config_ = config;
    stats_ = {};
    last_twai_counters_ = {};
    ring_.Reset();
    batch_length_ = 0U;
    next_transport_seq_ = 1ULL;
    next_observation_seq_ = 1ULL;
    last_emitted_ticks_ = start_ticks;
    last_heartbeat_ticks_ = start_ticks;
    last_sink_progress_ticks_ = start_ticks;
    worker_unquiesced_ = false;
    fault_reason_ = PassiveFaultReason::None;
    phase_ = PassiveSessionPhase::Starting;
    state_ = CaptureState::Running;

    if (!driver.InstallDriver()) {
        LatchStartupFault(PassiveFaultReason::DriverInstallFailed, clock, sink);
        return CaptureStatus::Cancelled;
    }

    if (!driver.StartDriver()) {
        driver.StopAndUninstall();
        LatchStartupFault(PassiveFaultReason::DriverStartFailed, clock, sink);
        return CaptureStatus::Cancelled;
    }

    if (!driver.StartRxWorker()) {
        driver.StopAndUninstall();
        LatchStartupFault(PassiveFaultReason::WorkerStartFailed, clock, sink);
        return CaptureStatus::Cancelled;
    }

    ovl::wire::HelloPayload hello{};
    hello.tick_frequency_hz = tick_freq;
    hello.resolution_ticks = tick_res;
    hello.capability_flags = ovl::wire::kCapabilityPassiveCanListenOnly;
    hello.origin_tag = ovl::wire::kOriginPhysical;

    std::array<std::uint8_t, ovl::wire::kHelloPayloadBytes> hello_buf{};
    std::size_t hello_len = 0U;
    if (ovl::wire::EncodeHelloPayload(
            hello,
            hello_buf.data(),
            hello_buf.size(),
            hello_len,
            ovl::wire::kProtocolMinorV11) != ovl::wire::WireStatus::Ok) {
        driver.StopAndUninstall();
        LatchStartupFault(PassiveFaultReason::HelloEncodeFailed, clock, sink);
        return CaptureStatus::EncodeFailure;
    }

    ovl::wire::FrameHeader hdr{};
    hdr.protocol_major = ovl::wire::kProtocolMajor;
    hdr.protocol_minor = ovl::wire::kProtocolMinorV11;
    hdr.message_type = ovl::wire::MessageType::Hello;
    hdr.boot_id = config_.boot_id;
    hdr.transport_seq = next_transport_seq_++;
    hdr.device_ticks = start_ticks;

    const CaptureStatus q_status = QueueOrFlushFrame(hdr, hello_buf.data(), hello_len, sink);
    if (q_status != CaptureStatus::Ok) {
        driver.StopAndUninstall();
        state_ = CaptureState::Faulted;
        phase_ = PassiveSessionPhase::Faulted;
        fault_reason_ = PassiveFaultReason::HelloWriteFailed;
        return q_status;
    }

    const CaptureStatus flush_status = FlushBatch(sink);
    if (flush_status != CaptureStatus::Ok) {
        driver.StopAndUninstall();
        state_ = CaptureState::Faulted;
        phase_ = PassiveSessionPhase::Faulted;
        fault_reason_ = PassiveFaultReason::HelloWriteFailed;
        return flush_status;
    }

    phase_ = PassiveSessionPhase::Capturing;
    state_ = CaptureState::Running;
    return CaptureStatus::Ok;
}

CaptureStatus PassiveCanCaptureSession::HandleStatusPing(
    std::uint64_t boot_id,
    IMonotonicClock& clock,
    IByteSink& sink,
    const TwaiErrorCounters& twai_counters) noexcept {
    if (phase_ == PassiveSessionPhase::Capturing) {
        const CaptureStatus pump_status = PumpAvailable(clock, sink, twai_counters, false);
        if (pump_status != CaptureStatus::Ok) {
            std::uint64_t fault_ticks = last_emitted_ticks_;
            (void)ReadMonotonicTicks(clock, fault_ticks);
            if (EmitDeviceStatus(
                    config_.boot_id,
                    fault_ticks,
                    ovl::wire::DeviceState::Faulted,
                    sink,
                    last_twai_counters_) == CaptureStatus::Ok) {
                (void)FlushBatch(sink);
            }
            return pump_status;
        }
    }

    std::uint64_t now_ticks = 0ULL;
    const CaptureStatus clk_status = ReadMonotonicTicks(clock, now_ticks);
    if (clk_status != CaptureStatus::Ok) {
        if (phase_ == PassiveSessionPhase::Capturing) {
            state_ = CaptureState::Faulted;
            phase_ = PassiveSessionPhase::Faulted;
            fault_reason_ = PassiveFaultReason::ClockFailure;
        }
        return clk_status;
    }

    ovl::wire::DeviceState wire_state = ovl::wire::DeviceState::TerminalComplete;
    TwaiErrorCounters effective_counters{};
    switch (phase_) {
        case PassiveSessionPhase::Idle:
            wire_state = ovl::wire::DeviceState::TerminalComplete;
            break;
        case PassiveSessionPhase::Starting:
            wire_state = ovl::wire::DeviceState::Running;
            break;
        case PassiveSessionPhase::Capturing:
            wire_state = ovl::wire::DeviceState::Running;
            last_twai_counters_ = twai_counters;
            effective_counters = twai_counters;
            break;
        case PassiveSessionPhase::Completed:
            wire_state = ovl::wire::DeviceState::TerminalComplete;
            effective_counters = last_twai_counters_;
            break;
        case PassiveSessionPhase::Faulted:
            wire_state = ovl::wire::DeviceState::Faulted;
            effective_counters = last_twai_counters_;
            break;
    }

    const std::uint64_t effective_boot_id = config_.boot_id != 0ULL ? config_.boot_id : boot_id;
    const CaptureStatus emit_status = EmitDeviceStatus(effective_boot_id, now_ticks, wire_state, sink, effective_counters);
    if (emit_status != CaptureStatus::Ok) {
        if (phase_ == PassiveSessionPhase::Capturing) {
            state_ = CaptureState::Faulted;
            phase_ = PassiveSessionPhase::Faulted;
            fault_reason_ = PassiveFaultReason::RuntimeFault;
        }
        return emit_status;
    }

    const std::uint64_t bytes_before_flush = stats_.bytes_written;
    const CaptureStatus flush_status = FlushBatch(sink);
    if (stats_.bytes_written > bytes_before_flush) {
        last_sink_progress_ticks_ = now_ticks;
    }
    if (flush_status != CaptureStatus::Ok && phase_ == PassiveSessionPhase::Capturing) {
        state_ = CaptureState::Faulted;
        phase_ = PassiveSessionPhase::Faulted;
        fault_reason_ = PassiveFaultReason::RuntimeFault;
    }
    return flush_status;
}

CaptureStatus PassiveCanCaptureSession::EmitHeartbeat(
    std::uint64_t ticks,
    IByteSink& sink,
    const TwaiErrorCounters& twai_counters) noexcept {
    RefreshRingTelemetry();

    ovl::wire::ClockHeartbeatPayload hb{};
    hb.emitted_observations = stats_.observations_emitted;
    hb.dropped_ring_frames = stats_.dropped_ring_frames;
    hb.twai_rx_missed_count = twai_counters.rx_missed_count;
    hb.twai_rx_overrun_count = twai_counters.rx_overrun_count;
    hb.twai_bus_error_count = twai_counters.bus_error_count;
    hb.queue_high_watermark = stats_.queue_high_watermark;

    std::array<std::uint8_t, ovl::wire::kClockHeartbeatPayloadBytes> hb_buf{};
    std::size_t hb_len = 0U;
    if (ovl::wire::EncodeClockHeartbeatPayload(hb, hb_buf.data(), hb_buf.size(), hb_len) != ovl::wire::WireStatus::Ok) {
        return CaptureStatus::EncodeFailure;
    }

    ovl::wire::FrameHeader hdr{};
    hdr.protocol_major = ovl::wire::kProtocolMajor;
    hdr.protocol_minor = ovl::wire::kProtocolMinorV11;
    hdr.message_type = ovl::wire::MessageType::ClockHeartbeat;
    hdr.boot_id = config_.boot_id;
    hdr.transport_seq = next_transport_seq_++;
    hdr.device_ticks = SaturateNonDecreasing(ticks, last_emitted_ticks_);
    last_emitted_ticks_ = hdr.device_ticks;
    last_heartbeat_ticks_ = hdr.device_ticks;

    const CaptureStatus status = QueueOrFlushFrame(hdr, hb_buf.data(), hb_len, sink);
    if (status == CaptureStatus::Ok) {
        ++stats_.heartbeats_emitted;
    }
    return status;
}

CaptureStatus PassiveCanCaptureSession::DrainRingBounded(
    IMonotonicClock& clock,
    IByteSink& sink,
    std::uint32_t max_frames,
    std::uint64_t max_elapsed_ticks,
    std::uint64_t entry_ticks,
    bool& hit_quantum_limit_out) noexcept {
    hit_quantum_limit_out = false;
    CapturedCanFrame frame{};
    std::array<std::uint8_t, ovl::wire::kCanFrameHeaderBytes + ovl::wire::kMaxCanClassicDataBytes> can_buf{};
    std::uint32_t frames_drained = 0U;

    while (frames_drained < max_frames && ring_.TryPop(frame)) {
        if (frame.device_ticks > kMaxSignedClockTicks) {
            return LatchRuntimeFault(
                PassiveFaultReason::RuntimeFault,
                0U,
                0U,
                CaptureStatus::ClockOverflow,
                clock,
                sink,
                last_twai_counters_);
        }
        if (next_observation_seq_ > kMaxSignedClockTicks) {
            return LatchRuntimeFault(
                PassiveFaultReason::RuntimeFault,
                0U,
                0U,
                CaptureStatus::ClockOverflow,
                clock,
                sink,
                last_twai_counters_);
        }
        if (frame.dlc > ovl::wire::kMaxCanClassicDataBytes) {
            ++stats_.rejected_oversized_dlc_frames;
            return LatchRuntimeFault(
                PassiveFaultReason::OversizedDlc,
                kWireErrOversizedDlc,
                static_cast<std::uint16_t>(frame.dlc),
                CaptureStatus::EncodeFailure,
                clock,
                sink,
                last_twai_counters_);
        }

        ovl::wire::CanFrameObservationPayload payload{};
        payload.observation_seq = next_observation_seq_++;
        payload.bus_id = config_.bus_id;
        payload.can_id = frame.can_id;
        payload.can_flags = frame.can_flags;
        payload.dlc = frame.dlc;
        payload.data = frame.data;

        std::size_t payload_len = 0U;
        if (ovl::wire::EncodeCanFrameObservationPayload(payload, can_buf.data(), can_buf.size(), payload_len) !=
            ovl::wire::WireStatus::Ok) {
            return LatchRuntimeFault(
                PassiveFaultReason::RuntimeFault,
                0U,
                0U,
                CaptureStatus::EncodeFailure,
                clock,
                sink,
                last_twai_counters_);
        }

        stats_.last_raw_dequeue_ticks = frame.device_ticks;
        std::uint64_t wire_ticks = frame.device_ticks;
        if (frame.device_ticks < last_emitted_ticks_) {
            ++stats_.timing_uncertainty_events;
            const std::uint64_t inversion = last_emitted_ticks_ - frame.device_ticks;
            if (inversion > stats_.max_tick_inversion_ticks) {
                stats_.max_tick_inversion_ticks = inversion;
            }
            wire_ticks = last_emitted_ticks_;
        }
        last_emitted_ticks_ = wire_ticks;

        ovl::wire::FrameHeader hdr{};
        hdr.protocol_major = ovl::wire::kProtocolMajor;
        hdr.protocol_minor = ovl::wire::kProtocolMinorV11;
        hdr.message_type = ovl::wire::MessageType::CanFrameObservation;
        hdr.boot_id = config_.boot_id;
        hdr.transport_seq = next_transport_seq_++;
        hdr.device_ticks = wire_ticks;

        const std::uint64_t bytes_before_queue = stats_.bytes_written;
        const CaptureStatus q_status = QueueOrFlushFrame(hdr, can_buf.data(), payload_len, sink);
        if (q_status != CaptureStatus::Ok) {
            const PassiveFaultReason reason =
                q_status == CaptureStatus::WriteStalled
                    ? PassiveFaultReason::HostLossWatchdog
                    : PassiveFaultReason::RuntimeFault;
            const std::uint16_t wire_err =
                q_status == CaptureStatus::WriteStalled ? kWireErrHostLossWatchdog : 0U;
            return LatchRuntimeFault(
                reason,
                wire_err,
                0U,
                q_status,
                clock,
                sink,
                last_twai_counters_);
        }
        ++stats_.observations_emitted;
        ++frames_drained;

        if (stats_.bytes_written > bytes_before_queue) {
            std::uint64_t check_ticks = entry_ticks;
            if (ReadMonotonicTicks(clock, check_ticks) == CaptureStatus::Ok) {
                last_sink_progress_ticks_ = check_ticks;
                if (max_elapsed_ticks > 0ULL &&
                    check_ticks >= entry_ticks &&
                    (check_ticks - entry_ticks) >= max_elapsed_ticks) {
                    hit_quantum_limit_out = true;
                    break;
                }
            }
        }
    }

    if (frames_drained >= max_frames && ring_.CountApprox() > 0U) {
        hit_quantum_limit_out = true;
    }
    return CaptureStatus::Ok;
}

CaptureStatus PassiveCanCaptureSession::PumpAvailable(
    IMonotonicClock& clock,
    IByteSink& sink,
    const TwaiErrorCounters& twai_counters,
    bool force_flush) noexcept {
    if (phase_ != PassiveSessionPhase::Capturing || state_ != CaptureState::Running) {
        return CaptureStatus::AlreadyExecuted;
    }

    last_twai_counters_ = twai_counters;

    std::uint64_t now_ticks = 0ULL;
    const CaptureStatus entry_clk_status = ReadMonotonicTicks(clock, now_ticks);
    if (entry_clk_status != CaptureStatus::Ok) {
        return LatchRuntimeFault(
            PassiveFaultReason::ClockFailure,
            0U,
            0U,
            entry_clk_status,
            clock,
            sink,
            twai_counters);
    }

    bool hit_quantum_limit = false;
    const std::uint64_t bytes_before_pump = stats_.bytes_written;
    const CaptureStatus drain_status = DrainRingBounded(
        clock,
        sink,
        config_.pump_max_frames_per_call,
        config_.pump_max_elapsed_ticks,
        now_ticks,
        hit_quantum_limit);
    if (drain_status != CaptureStatus::Ok) {
        return drain_status;
    }

    if (stats_.bytes_written > bytes_before_pump &&
        last_sink_progress_ticks_ > now_ticks) {
        now_ticks = last_sink_progress_ticks_;
    }

    if (config_.heartbeat_interval_ticks > 0ULL &&
        now_ticks >= last_heartbeat_ticks_ &&
        (now_ticks - last_heartbeat_ticks_) >= config_.heartbeat_interval_ticks) {
        const CaptureStatus hb_status = EmitHeartbeat(now_ticks, sink, twai_counters);
        if (hb_status != CaptureStatus::Ok) {
            return LatchRuntimeFault(
                PassiveFaultReason::RuntimeFault,
                0U,
                0U,
                hb_status,
                clock,
                sink,
                twai_counters);
        }
        force_flush = true;
    }

    RefreshRingTelemetry();
    if (force_flush && batch_length_ > 0U) {
        const std::uint64_t bytes_before_flush = stats_.bytes_written;
        const CaptureStatus flush_status = FlushBatch(sink);
        if (stats_.bytes_written > bytes_before_flush) {
            last_sink_progress_ticks_ = now_ticks;
        }
        if (flush_status != CaptureStatus::Ok) {
            const PassiveFaultReason reason =
                flush_status == CaptureStatus::WriteStalled
                    ? PassiveFaultReason::HostLossWatchdog
                    : PassiveFaultReason::RuntimeFault;
            const std::uint16_t wire_err =
                flush_status == CaptureStatus::WriteStalled ? kWireErrHostLossWatchdog : 0U;
            return LatchRuntimeFault(
                reason,
                wire_err,
                0U,
                flush_status,
                clock,
                sink,
                twai_counters);
        }
    }

    if (config_.host_loss_watchdog_ticks > 0ULL &&
        now_ticks >= last_sink_progress_ticks_ &&
        (now_ticks - last_sink_progress_ticks_) >= config_.host_loss_watchdog_ticks) {
        return LatchRuntimeFault(
            PassiveFaultReason::HostLossWatchdog,
            kWireErrHostLossWatchdog,
            0U,
            CaptureStatus::WriteStalled,
            clock,
            sink,
            twai_counters);
    }

    return CaptureStatus::Ok;
}

CaptureStatus PassiveCanCaptureSession::Stop(
    IMonotonicClock& clock,
    IByteSink& sink,
    const TwaiErrorCounters& twai_counters) noexcept {
    if (phase_ != PassiveSessionPhase::Capturing || state_ != CaptureState::Running) {
        return CaptureStatus::AlreadyExecuted;
    }

    last_twai_counters_ = twai_counters;

    std::uint64_t drain_start_ticks = last_emitted_ticks_;
    const CaptureStatus start_clk_status = ReadMonotonicTicks(clock, drain_start_ticks);
    if (start_clk_status != CaptureStatus::Ok) {
        return LatchRuntimeFault(
            PassiveFaultReason::ClockFailure,
            0U,
            0U,
            start_clk_status,
            clock,
            sink,
            twai_counters);
    }

    bool hit_limit = false;
    const CaptureStatus drain_status = DrainRingBounded(
        clock,
        sink,
        config_.stop_drain_max_frames,
        0ULL,
        drain_start_ticks,
        hit_limit);
    if (drain_status != CaptureStatus::Ok) {
        return drain_status;
    }

    if (hit_limit || ring_.CountApprox() > 0U) {
        return LatchRuntimeFault(
            PassiveFaultReason::StopDrainIncomplete,
            kWireErrStopDrainIncomplete,
            0U,
            CaptureStatus::WriteStalled,
            clock,
            sink,
            twai_counters);
    }

    last_twai_counters_ = twai_counters;

    std::uint64_t end_ticks = drain_start_ticks;
    const CaptureStatus clk_status = ReadMonotonicTicks(clock, end_ticks);
    if (clk_status != CaptureStatus::Ok) {
        return LatchRuntimeFault(
            PassiveFaultReason::ClockFailure,
            0U,
            0U,
            clk_status,
            clock,
            sink,
            twai_counters);
    }

    // Emit a closing heartbeat so host sees exact final hardware TWAI and ring drop counters.
    const CaptureStatus hb_status = EmitHeartbeat(end_ticks, sink, twai_counters);
    if (hb_status != CaptureStatus::Ok) {
        return LatchRuntimeFault(
            PassiveFaultReason::RuntimeFault,
            0U,
            0U,
            hb_status,
            clock,
            sink,
            twai_counters);
    }

    const CaptureStatus st_status = EmitDeviceStatus(
        config_.boot_id,
        end_ticks,
        ovl::wire::DeviceState::TerminalComplete,
        sink,
        twai_counters);
    if (st_status != CaptureStatus::Ok) {
        return LatchRuntimeFault(
            PassiveFaultReason::RuntimeFault,
            0U,
            0U,
            st_status,
            clock,
            sink,
            twai_counters);
    }

    const CaptureStatus flush_status = FlushBatch(sink);
    if (flush_status != CaptureStatus::Ok) {
        return LatchRuntimeFault(
            PassiveFaultReason::RuntimeFault,
            0U,
            0U,
            flush_status,
            clock,
            sink,
            twai_counters);
    }

    if (!sink.Flush()) {
        return LatchRuntimeFault(
            PassiveFaultReason::RuntimeFault,
            0U,
            0U,
            CaptureStatus::WriteFailure,
            clock,
            sink,
            twai_counters);
    }

    state_ = CaptureState::Completed;
    phase_ = PassiveSessionPhase::Completed;
    return CaptureStatus::Ok;
}

CaptureStatus PassiveCanCaptureSession::Stop(
    IMonotonicClock& clock,
    IByteSink& sink,
    IPassiveCanDriver& driver) noexcept {
    if (phase_ != PassiveSessionPhase::Capturing || state_ != CaptureState::Running) {
        return CaptureStatus::AlreadyExecuted;
    }

    const TwaiStopResult stop_res = driver.StopAndQuiesce();

    if (!stop_res.worker_quiesced) {
        worker_unquiesced_ = true;
        return LatchRuntimeFault(
            PassiveFaultReason::WorkerQuiesceTimeout,
            kWireErrWorkerQuiesceTimeout,
            0U,
            CaptureStatus::Cancelled,
            clock,
            sink,
            last_twai_counters_);
    }

    if (!stop_res.cutoff_ok || !stop_res.uninstall_ok) {
        return LatchRuntimeFault(
            PassiveFaultReason::CutoffFailed,
            kWireErrCutoffFailed,
            0U,
            CaptureStatus::Cancelled,
            clock,
            sink,
            last_twai_counters_);
    }

    stats_.unread_driver_frames_at_stop = stop_res.unread_rx_frames;
    stats_.non_timeout_rx_errors = stop_res.non_timeout_rx_errors;

    std::uint64_t drain_start_ticks = last_emitted_ticks_;
    (void)ReadMonotonicTicks(clock, drain_start_ticks);

    // Drain any buffered ring prefix (safe because worker has quiesced).
    bool hit_limit = false;
    const CaptureStatus drain_status = DrainRingBounded(
        clock,
        sink,
        config_.stop_drain_max_frames,
        0ULL,
        drain_start_ticks,
        hit_limit);
    if (drain_status != CaptureStatus::Ok) {
        return drain_status;
    }

    if (hit_limit || ring_.CountApprox() > 0U) {
        return LatchRuntimeFault(
            PassiveFaultReason::StopDrainIncomplete,
            kWireErrStopDrainIncomplete,
            0U,
            CaptureStatus::WriteStalled,
            clock,
            sink,
            last_twai_counters_);
    }

    if (!stop_res.counters_valid) {
        // Never manufacture zero counters when twai_get_status_info fails; withhold TerminalComplete.
        return LatchRuntimeFault(
            PassiveFaultReason::CounterReadFailed,
            kWireErrCounterReadFailed,
            0U,
            CaptureStatus::Cancelled,
            clock,
            sink,
            last_twai_counters_);
    }

    last_twai_counters_ = stop_res.counters;

    if (stop_res.unread_rx_frames > 0U) {
        const std::uint16_t detail = static_cast<std::uint16_t>(
            std::min<std::uint32_t>(stop_res.unread_rx_frames, 65535U));
        return LatchRuntimeFault(
            PassiveFaultReason::UnreadDriverFrames,
            kWireErrUnreadDriverFrames,
            detail,
            CaptureStatus::Cancelled,
            clock,
            sink,
            stop_res.counters,
            stop_res.unread_rx_frames);
    }

    if (stop_res.non_timeout_rx_errors > 0U) {
        const std::uint16_t detail = static_cast<std::uint16_t>(
            std::min<std::uint32_t>(stop_res.non_timeout_rx_errors, 65535U));
        return LatchRuntimeFault(
            PassiveFaultReason::NonTimeoutRxError,
            kWireErrNonTimeoutRxError,
            detail,
            CaptureStatus::Cancelled,
            clock,
            sink,
            stop_res.counters);
    }

    std::uint64_t end_ticks = drain_start_ticks;
    const CaptureStatus clk_status = ReadMonotonicTicks(clock, end_ticks);
    if (clk_status != CaptureStatus::Ok) {
        return LatchRuntimeFault(
            PassiveFaultReason::ClockFailure,
            0U,
            0U,
            clk_status,
            clock,
            sink,
            stop_res.counters);
    }

    const CaptureStatus hb_status = EmitHeartbeat(end_ticks, sink, stop_res.counters);
    if (hb_status != CaptureStatus::Ok) {
        return LatchRuntimeFault(
            PassiveFaultReason::RuntimeFault,
            0U,
            0U,
            hb_status,
            clock,
            sink,
            stop_res.counters);
    }

    const CaptureStatus st_status = EmitDeviceStatus(
        config_.boot_id,
        end_ticks,
        ovl::wire::DeviceState::TerminalComplete,
        sink,
        stop_res.counters);
    if (st_status != CaptureStatus::Ok) {
        return LatchRuntimeFault(
            PassiveFaultReason::RuntimeFault,
            0U,
            0U,
            st_status,
            clock,
            sink,
            stop_res.counters);
    }

    const CaptureStatus flush_status = FlushBatch(sink);
    if (flush_status != CaptureStatus::Ok) {
        return LatchRuntimeFault(
            PassiveFaultReason::RuntimeFault,
            0U,
            0U,
            flush_status,
            clock,
            sink,
            stop_res.counters);
    }

    if (!sink.Flush()) {
        return LatchRuntimeFault(
            PassiveFaultReason::RuntimeFault,
            0U,
            0U,
            CaptureStatus::WriteFailure,
            clock,
            sink,
            stop_res.counters);
    }

    state_ = CaptureState::Completed;
    phase_ = PassiveSessionPhase::Completed;
    return CaptureStatus::Ok;
}

CaptureStatus PassiveCanCaptureSession::FaultOnHostLoss(
    IMonotonicClock& clock,
    IByteSink& sink,
    IPassiveCanDriver& driver) noexcept {
    if (phase_ != PassiveSessionPhase::Capturing || state_ != CaptureState::Running) {
        return CaptureStatus::AlreadyExecuted;
    }

    const TwaiStopResult stop_res = driver.StopAndQuiesce();
    if (!stop_res.worker_quiesced) {
        worker_unquiesced_ = true;
    }
    const TwaiErrorCounters& effective =
        stop_res.counters_valid ? stop_res.counters : last_twai_counters_;
    return LatchRuntimeFault(
        PassiveFaultReason::HostLossWatchdog,
        kWireErrHostLossWatchdog,
        0U,
        CaptureStatus::WriteStalled,
        clock,
        sink,
        effective,
        stop_res.unread_rx_frames);
}

}  // namespace ovl::firmware
