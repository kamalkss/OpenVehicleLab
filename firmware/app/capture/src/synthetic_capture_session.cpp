#include "ovl/wire_codec.hpp"
#include "ovl/firmware/synthetic_capture_session.hpp"

#include <array>
#include <cstring>

namespace ovl::firmware {
namespace {

std::uint64_t NextSplitMix64(std::uint64_t& state) noexcept {
    state += 0x9E3779B97F4A7C15ULL;
    std::uint64_t z = state;
    z = (z ^ (z >> 30U)) * 0xBF58476D1CE4E5B9ULL;
    z = (z ^ (z >> 27U)) * 0x94D049BB133111EBULL;
    return z ^ (z >> 31U);
}

void EncodeRawV1(std::uint16_t tag, std::uint16_t raw_val, std::array<std::uint8_t, ovl::wire::kSyntheticRawV1Bytes>& out) noexcept {
    out.fill(0);
    out[0] = static_cast<std::uint8_t>(tag & 0xFFU);
    out[1] = static_cast<std::uint8_t>((tag >> 8U) & 0xFFU);
    out[2] = static_cast<std::uint8_t>(raw_val & 0xFFU);
    out[3] = static_cast<std::uint8_t>((raw_val >> 8U) & 0xFFU);
}

bool IsCancelled(const bool* flag) noexcept {
    return flag != nullptr && *flag;
}

CaptureStatus ReadMonotonicTicks(
    IMonotonicClock& clock,
    bool has_previous,
    std::uint64_t previous_ticks,
    std::uint64_t& ticks_out) noexcept {
    std::uint64_t current = 0;
    if (!clock.TryReadTicks(current)) {
        return CaptureStatus::ClockFailure;
    }

    if (current > kMaxSignedClockTicks) {
        return CaptureStatus::ClockOverflow;
    }

    if (has_previous && current < previous_ticks) {
        return CaptureStatus::ClockBackward;
    }

    ticks_out = current;
    return CaptureStatus::Ok;
}

}  // namespace

SyntheticCaptureSession::SyntheticCaptureSession(const CaptureConfig& config) noexcept
    : config_(config) {}

CaptureStatus SyntheticCaptureSession::WriteFrame(
    const ovl::wire::FrameHeader& header,
    const std::uint8_t* payload,
    std::size_t payload_length,
    IByteSink& sink,
    const bool* cancel_requested) noexcept {
    std::array<std::uint8_t, ovl::wire::kMaxWireFrameBytes> wire{};
    std::size_t wire_len = 0;
    if (ovl::wire::EncodeWireFrame(header, payload, payload_length, wire.data(), wire.size(), wire_len) !=
        ovl::wire::WireStatus::Ok) {
        return CaptureStatus::EncodeFailure;
    }

    std::size_t offset = 0;
    std::uint32_t zero_progress = 0;
    while (offset < wire_len) {
        if (IsCancelled(cancel_requested)) {
            return CaptureStatus::Cancelled;
        }

        const std::size_t remaining = wire_len - offset;
        const SinkWriteResult wr = sink.Write(wire.data() + offset, remaining);
        if (wr.status != SinkWriteStatus::Ok || wr.bytes_written > remaining) {
            return CaptureStatus::WriteFailure;
        }

        if (wr.bytes_written == 0U) {
            if (zero_progress >= config_.max_zero_progress_retries) {
                return CaptureStatus::WriteStalled;
            }
            ++zero_progress;
            continue;
        }

        zero_progress = 0;
        offset += wr.bytes_written;
        stats_.bytes_written += static_cast<std::uint64_t>(wr.bytes_written);
    }

    ++stats_.frames_written;
    stats_.last_transport_seq = header.transport_seq;
    return CaptureStatus::Ok;
}

CaptureStatus SyntheticCaptureSession::RunOnce(
    IMonotonicClock& clock,
    IByteSink& sink,
    const bool* cancel_requested) noexcept {
    if (state_ != CaptureState::Idle) {
        return CaptureStatus::AlreadyExecuted;
    }

    const std::uint64_t tick_freq = clock.TickFrequencyHz();
    const std::uint64_t tick_res = clock.ResolutionTicks();
    if (config_.boot_id == 0ULL ||
        config_.observation_count > kMaxSyntheticCaptureObservations ||
        config_.max_zero_progress_retries == 0U ||
        tick_freq == 0ULL ||
        tick_freq > kMaxSignedClockTicks ||
        tick_res > kMaxSignedClockTicks) {
        state_ = CaptureState::Faulted;
        return CaptureStatus::InvalidConfig;
    }

    state_ = CaptureState::Running;
    std::uint64_t transport_seq = 0;
    std::uint64_t last_ticks = 0;
    bool has_ticks = false;

    if (IsCancelled(cancel_requested)) {
        state_ = CaptureState::Faulted;
        return CaptureStatus::Cancelled;
    }

    const CaptureStatus hello_clk_status = ReadMonotonicTicks(clock, false, 0ULL, last_ticks);
    if (hello_clk_status != CaptureStatus::Ok) {
        state_ = CaptureState::Faulted;
        return hello_clk_status;
    }
    has_ticks = true;

    ovl::wire::HelloPayload hello{};
    hello.tick_frequency_hz = tick_freq;
    hello.resolution_ticks = tick_res;
    hello.capability_flags = 1U;
    hello.origin_tag = ovl::wire::kOriginSynthetic;

    std::array<std::uint8_t, ovl::wire::kHelloPayloadBytes> hello_buf{};
    std::size_t hello_len = 0;
    if (ovl::wire::EncodeHelloPayload(hello, hello_buf.data(), hello_buf.size(), hello_len) !=
        ovl::wire::WireStatus::Ok) {
        state_ = CaptureState::Faulted;
        return CaptureStatus::EncodeFailure;
    }

    ovl::wire::FrameHeader hdr{};
    hdr.message_type = ovl::wire::MessageType::Hello;
    hdr.boot_id = config_.boot_id;
    hdr.transport_seq = ++transport_seq;
    hdr.device_ticks = last_ticks;

    const CaptureStatus hello_wr = WriteFrame(hdr, hello_buf.data(), hello_len, sink, cancel_requested);
    if (hello_wr != CaptureStatus::Ok) {
        state_ = CaptureState::Faulted;
        return hello_wr;
    }

    std::uint64_t rng = config_.seed;
    const std::uint32_t mid_status_point = config_.observation_count / 2U;

    for (std::uint32_t i = 0; i < config_.observation_count; ++i) {
        if (IsCancelled(cancel_requested)) {
            state_ = CaptureState::Faulted;
            return CaptureStatus::Cancelled;
        }

        const CaptureStatus obs_clk = ReadMonotonicTicks(clock, has_ticks, last_ticks, last_ticks);
        if (obs_clk != CaptureStatus::Ok) {
            state_ = CaptureState::Faulted;
            return obs_clk;
        }

        const bool is_rpm = (i % 2U) == 0U;
        const std::uint64_t draw = NextSplitMix64(rng);
        ovl::wire::SyntheticObservationPayload obs{};
        obs.observation_seq = static_cast<std::uint64_t>(i) + 1ULL;
        obs.channel_id = is_rpm ? 1U : 2U;
        obs.format_tag = ovl::wire::kFormatSyntheticRawV1;
        obs.raw_length = ovl::wire::kSyntheticRawV1Bytes;
        const std::uint16_t raw_val = is_rpm
            ? static_cast<std::uint16_t>(2800U + (draw % 400U))
            : static_cast<std::uint16_t>(1100U + (draw % 200U));
        EncodeRawV1(is_rpm ? 1U : 2U, raw_val, obs.raw_bytes);

        std::array<std::uint8_t, ovl::wire::kSyntheticObsHeaderBytes + ovl::wire::kSyntheticRawV1Bytes> obs_buf{};
        std::size_t obs_len = 0;
        if (ovl::wire::EncodeSyntheticObservationPayload(obs, obs_buf.data(), obs_buf.size(), obs_len) !=
            ovl::wire::WireStatus::Ok) {
            state_ = CaptureState::Faulted;
            return CaptureStatus::EncodeFailure;
        }

        hdr.message_type = ovl::wire::MessageType::SyntheticObservation;
        hdr.transport_seq = ++transport_seq;
        hdr.device_ticks = last_ticks;

        const CaptureStatus obs_wr = WriteFrame(hdr, obs_buf.data(), obs_len, sink, cancel_requested);
        if (obs_wr != CaptureStatus::Ok) {
            state_ = CaptureState::Faulted;
            return obs_wr;
        }

        ++stats_.observations_emitted;

        if (config_.emit_mid_capture_status && (i + 1U) == mid_status_point && config_.observation_count > 1U) {
            const CaptureStatus mid_clk = ReadMonotonicTicks(clock, has_ticks, last_ticks, last_ticks);
            if (mid_clk != CaptureStatus::Ok) {
                state_ = CaptureState::Faulted;
                return mid_clk;
            }

            ovl::wire::DeviceStatusPayload mid_status{};
            mid_status.emitted_observations = stats_.observations_emitted;
            mid_status.dropped_observations = 0ULL;
            mid_status.queue_high_watermark = 1U;
            mid_status.device_state = ovl::wire::DeviceState::Running;

            std::array<std::uint8_t, ovl::wire::kDeviceStatusPayloadBytes> mid_buf{};
            std::size_t mid_len = 0;
            if (ovl::wire::EncodeDeviceStatusPayload(mid_status, mid_buf.data(), mid_buf.size(), mid_len) !=
                ovl::wire::WireStatus::Ok) {
                state_ = CaptureState::Faulted;
                return CaptureStatus::EncodeFailure;
            }

            hdr.message_type = ovl::wire::MessageType::DeviceStatus;
            hdr.transport_seq = ++transport_seq;
            hdr.device_ticks = last_ticks;
            const CaptureStatus mid_wr = WriteFrame(hdr, mid_buf.data(), mid_len, sink, cancel_requested);
            if (mid_wr != CaptureStatus::Ok) {
                state_ = CaptureState::Faulted;
                return mid_wr;
            }
        }
    }

    if (IsCancelled(cancel_requested)) {
        state_ = CaptureState::Faulted;
        return CaptureStatus::Cancelled;
    }

    const CaptureStatus term_clk = ReadMonotonicTicks(clock, has_ticks, last_ticks, last_ticks);
    if (term_clk != CaptureStatus::Ok) {
        state_ = CaptureState::Faulted;
        return term_clk;
    }

    ovl::wire::DeviceStatusPayload term{};
    term.emitted_observations = stats_.observations_emitted;
    term.dropped_observations = 0ULL;
    term.queue_high_watermark = 1U;
    term.device_state = ovl::wire::DeviceState::TerminalComplete;

    std::array<std::uint8_t, ovl::wire::kDeviceStatusPayloadBytes> term_buf{};
    std::size_t term_len = 0;
    if (ovl::wire::EncodeDeviceStatusPayload(term, term_buf.data(), term_buf.size(), term_len) !=
        ovl::wire::WireStatus::Ok) {
        state_ = CaptureState::Faulted;
        return CaptureStatus::EncodeFailure;
    }

    hdr.message_type = ovl::wire::MessageType::DeviceStatus;
    hdr.transport_seq = ++transport_seq;
    hdr.device_ticks = last_ticks;

    const CaptureStatus term_wr = WriteFrame(hdr, term_buf.data(), term_len, sink, cancel_requested);
    if (term_wr != CaptureStatus::Ok) {
        state_ = CaptureState::Faulted;
        return term_wr;
    }

    if (!sink.Flush()) {
        state_ = CaptureState::Faulted;
        return CaptureStatus::WriteFailure;
    }

    state_ = CaptureState::Completed;
    return CaptureStatus::Ok;
}

}  // namespace ovl::firmware
