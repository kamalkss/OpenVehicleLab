#pragma once

#include <cstddef>
#include <cstdint>

#include "ovl/wire_types.hpp"
#include "ovl/firmware/capture_interfaces.hpp"

namespace ovl::firmware {

inline constexpr std::uint32_t kMaxSyntheticCaptureObservations = 10000U;
inline constexpr std::uint64_t kMaxSignedClockTicks = 9223372036854775807ULL;  // INT64_MAX

struct CaptureConfig {
    std::uint64_t boot_id = 0;
    std::uint64_t seed = 1ULL;
    std::uint32_t observation_count = 2U;
    std::uint32_t max_zero_progress_retries = 4U;
    bool emit_mid_capture_status = false;
};

enum class CaptureState : std::uint8_t {
    Idle = 0,
    Running = 1,
    Completed = 2,
    Faulted = 3,
};

enum class CaptureStatus : std::uint8_t {
    Ok = 0,
    InvalidConfig = 1,
    AlreadyExecuted = 2,
    ClockFailure = 3,
    ClockBackward = 4,
    ClockOverflow = 5,
    EncodeFailure = 6,
    WriteFailure = 7,
    WriteStalled = 8,
    Cancelled = 9,
};

struct CaptureStats {
    std::uint64_t frames_written = 0;
    std::uint64_t observations_emitted = 0;
    std::uint64_t bytes_written = 0;
    std::uint64_t last_transport_seq = 0;
};

/// Single-shot, zero-heap synthetic OVL-WIRE-1 capture session.
/// Never auto-rearms after completion or fault; rejects any repeated RunOnce call.
/// Cancellation is cooperatively polled on the calling task; the flag must not be concurrently modified.
class SyntheticCaptureSession final {
public:
    explicit SyntheticCaptureSession(const CaptureConfig& config) noexcept;

    CaptureState State() const noexcept { return state_; }
    const CaptureStats& Stats() const noexcept { return stats_; }
    const CaptureConfig& Config() const noexcept { return config_; }

    /// Executes at most one bounded capture on this instance.
    /// Does NOT emit DeviceStatus(TerminalComplete) if any failure or cancellation occurs.
    CaptureStatus RunOnce(
        IMonotonicClock& clock,
        IByteSink& sink,
        const bool* cancel_requested = nullptr) noexcept;

private:
    CaptureStatus WriteFrame(
        const ovl::wire::FrameHeader& header,
        const std::uint8_t* payload,
        std::size_t payload_length,
        IByteSink& sink,
        const bool* cancel_requested) noexcept;

    CaptureConfig config_{};
    CaptureState state_ = CaptureState::Idle;
    CaptureStats stats_{};
};

}  // namespace ovl::firmware
