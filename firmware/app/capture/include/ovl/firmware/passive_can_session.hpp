#pragma once

#include <array>
#include <cstddef>
#include <cstdint>

#include "ovl/firmware/capture_interfaces.hpp"
#include "ovl/firmware/spsc_ring_buffer.hpp"
#include "ovl/firmware/synthetic_capture_session.hpp"
#include "ovl/wire_types.hpp"

namespace ovl::firmware {

inline constexpr std::size_t kPassiveCanRingCapacity = 2048U;
inline constexpr std::size_t kPassiveCanBatchBufferBytes = 4096U;
inline constexpr std::uint32_t kDefaultPumpMaxFramesPerCall = 64U;
inline constexpr std::uint64_t kDefaultPumpMaxElapsedTicks = 20000ULL;
inline constexpr std::uint64_t kDefaultHostLossWatchdogTicks = 5000000ULL;

inline constexpr std::uint16_t kWireErrWorkerQuiesceTimeout = 0x0101U;
inline constexpr std::uint16_t kWireErrCounterReadFailed = 0x0102U;
inline constexpr std::uint16_t kWireErrCutoffFailed = 0x0103U;
inline constexpr std::uint16_t kWireErrUnreadDriverFrames = 0x0104U;
inline constexpr std::uint16_t kWireErrNonTimeoutRxError = 0x0105U;
inline constexpr std::uint16_t kWireErrOversizedDlc = 0x0106U;
inline constexpr std::uint16_t kWireErrHostLossWatchdog = 0x0107U;
inline constexpr std::uint16_t kWireErrStopDrainIncomplete = 0x0108U;

struct CapturedCanFrame {
    std::uint64_t device_ticks = 0;
    std::uint32_t can_id = 0;
    std::uint8_t can_flags = 0;
    std::uint8_t dlc = 0;
    std::array<std::uint8_t, ovl::wire::kMaxCanClassicDataBytes> data{};
};

struct TwaiErrorCounters {
    std::uint32_t rx_missed_count = 0;
    std::uint32_t rx_overrun_count = 0;
    std::uint32_t bus_error_count = 0;
};

struct TwaiStatusReadResult {
    bool valid = false;
    TwaiErrorCounters counters{};
    std::uint32_t unread_rx_frames = 0;
    std::uint32_t non_timeout_rx_errors = 0;
};

struct TwaiStopResult {
    bool cutoff_ok = false;
    bool worker_quiesced = false;
    bool counters_valid = false;
    bool uninstall_ok = false;
    TwaiErrorCounters counters{};
    std::uint32_t unread_rx_frames = 0;
    std::uint32_t non_timeout_rx_errors = 0;
};

struct PassiveCanSessionConfig {
    std::uint64_t boot_id = 0;
    std::uint16_t bus_id = 1U;
    std::uint32_t max_zero_progress_retries = 8U;
    std::size_t batch_flush_threshold_bytes = 3500U;
    std::uint64_t heartbeat_interval_ticks = 1000000ULL;
    std::uint32_t pump_max_frames_per_call = kDefaultPumpMaxFramesPerCall;
    std::uint64_t pump_max_elapsed_ticks = kDefaultPumpMaxElapsedTicks;
    std::uint32_t stop_drain_max_frames = static_cast<std::uint32_t>(kPassiveCanRingCapacity);
    std::uint64_t host_loss_watchdog_ticks = kDefaultHostLossWatchdogTicks;
};

struct PassiveCanSessionStats {
    std::uint64_t frames_written = 0;
    std::uint64_t observations_emitted = 0;
    std::uint64_t bytes_written = 0;
    std::uint64_t last_transport_seq = 0;
    std::uint64_t heartbeats_emitted = 0;
    std::uint64_t dropped_ring_frames = 0;
    std::uint32_t queue_high_watermark = 0;
    std::uint64_t rejected_oversized_dlc_frames = 0;
    std::uint64_t timing_uncertainty_events = 0;
    std::uint64_t last_raw_dequeue_ticks = 0;
    std::uint64_t max_tick_inversion_ticks = 0;
    std::uint32_t unread_driver_frames_at_stop = 0;
    std::uint32_t non_timeout_rx_errors = 0;
};

enum class PassiveSessionPhase : std::uint8_t {
    Idle = 0,
    Starting = 1,
    Capturing = 2,
    Completed = 3,
    Faulted = 4,
};

enum class PassiveFaultReason : std::uint8_t {
    None = 0,
    InvalidConfig = 1,
    ClockFailure = 2,
    DriverInstallFailed = 3,
    DriverStartFailed = 4,
    WorkerStartFailed = 5,
    HelloEncodeFailed = 6,
    HelloWriteFailed = 7,
    RuntimeFault = 8,
    WorkerQuiesceTimeout = 9,
    CounterReadFailed = 10,
    CutoffFailed = 11,
    UnreadDriverFrames = 12,
    NonTimeoutRxError = 13,
    OversizedDlc = 14,
    HostLossWatchdog = 15,
    StopDrainIncomplete = 16,
};

/// Injected passive CAN driver and RX worker lifecycle hooks for portable startup/teardown.
class IPassiveCanDriver {
public:
    virtual ~IPassiveCanDriver() = default;

    virtual bool InstallDriver() noexcept = 0;
    virtual bool StartDriver() noexcept = 0;
    virtual bool StartRxWorker() noexcept = 0;
    virtual void StopAndUninstall() noexcept = 0;

    /// Reads current TWAI error counters without manufacturing zeros on failure.
    virtual TwaiStatusReadResult ReadStatus() noexcept {
        return TwaiStatusReadResult{true, {}, 0U, 0U};
    }

    /// Executes bounded acquisition cutoff, waits for RX worker quiescence acknowledgement,
    /// drains/accounts for unread driver RX queue frames, reads final counters BEFORE uninstall,
    /// and uninstalls TWAI only if the worker has quiesced.
    virtual TwaiStopResult StopAndQuiesce() noexcept {
        StopAndUninstall();
        TwaiStopResult res{};
        res.cutoff_ok = true;
        res.worker_quiesced = true;
        res.counters_valid = true;
        res.uninstall_ok = true;
        return res;
    }
};

/// Real-time passive CAN capture session bridging a Core-1 SPSC producer ring
/// to a batched OVL-WIRE-1 v1.1 COBS+CRC-32C stream on Core 0.
/// Allocate statically or on heap (contains ~52 KB ring + batch buffer; do not place on an 8 KB task stack).
class PassiveCanCaptureSession final {
public:
    PassiveCanCaptureSession() noexcept = default;

    PassiveCanCaptureSession(const PassiveCanCaptureSession&) = delete;
    PassiveCanCaptureSession& operator=(const PassiveCanCaptureSession&) = delete;

    CaptureState State() const noexcept { return state_; }
    PassiveSessionPhase Phase() const noexcept { return phase_; }
    PassiveFaultReason LastFaultReason() const noexcept { return fault_reason_; }
    const PassiveCanSessionStats& Stats() const noexcept { return stats_; }
    const TwaiErrorCounters& LastTwaiCounters() const noexcept { return last_twai_counters_; }
    std::uint64_t DroppedRingFrames() const noexcept { return ring_.DroppedCount(); }
    std::uint32_t QueueHighWatermark() const noexcept { return ring_.HighWatermark(); }
    std::size_t RingCountApprox() const noexcept { return ring_.CountApprox(); }
    bool HasTimingUncertainty() const noexcept { return stats_.timing_uncertainty_events > 0ULL; }
    bool HasUnquiescedWorker() const noexcept { return worker_unquiesced_; }

    /// Wait-free producer entry point (safe to call from dedicated Core-1 CAN RX task).
    bool PushFrameFromProducer(const CapturedCanFrame& frame) noexcept {
        return ring_.TryPush(frame);
    }

    /// Resets session to Idle after a completed or faulted capture (caller must ensure producer is stopped).
    void Reset() noexcept;

    /// Validates configuration/clock, installs & starts passive driver + RX worker, and only then
    /// sends v1.1 Hello (Physical + PassiveCanListenOnly). Preserves frames arriving between
    /// driver start and Hello completion. Latches Faulted on any failure without leaking workers.
    CaptureStatus Start(
        const PassiveCanSessionConfig& config,
        IMonotonicClock& clock,
        IByteSink& sink,
        IPassiveCanDriver& driver) noexcept;

    /// Convenience overload using a no-op driver (for offline ring/session tests without driver hooks).
    CaptureStatus Start(const PassiveCanSessionConfig& config, IMonotonicClock& clock, IByteSink& sink) noexcept;

    /// Handles StatusPing across Idle, Starting, Capturing (including before first 1 s heartbeat),
    /// Completed, and Faulted states without arming or auto-retrying capture.
    CaptureStatus HandleStatusPing(
        std::uint64_t boot_id,
        IMonotonicClock& clock,
        IByteSink& sink,
        const TwaiErrorCounters& twai_counters) noexcept;

    /// Consumer pump (Core 0): drains available CAN frames into batched COBS frames, emits periodic
    /// ClockHeartbeat frames, and flushes to sink when full or force_flush is requested.
    CaptureStatus PumpAvailable(
        IMonotonicClock& clock,
        IByteSink& sink,
        const TwaiErrorCounters& twai_counters,
        bool force_flush) noexcept;

    /// Cleanly drains buffered frames, emits final heartbeat & DeviceStatus(TerminalComplete) when
    /// un-faulted, flushes sink, and transitions to Completed (or Faulted on failure).
    CaptureStatus Stop(
        IMonotonicClock& clock,
        IByteSink& sink,
        const TwaiErrorCounters& twai_counters) noexcept;

    /// Executes full SB03 cutoff + worker quiescence acknowledgement + final counter snapshot
    /// before driver uninstall, bounded ring drain, and TerminalComplete or Faulted outcome.
    CaptureStatus Stop(
        IMonotonicClock& clock,
        IByteSink& sink,
        IPassiveCanDriver& driver) noexcept;

    /// Latches HostLossWatchdog fault and stops driver/worker safely when host disappears.
    CaptureStatus FaultOnHostLoss(
        IMonotonicClock& clock,
        IByteSink& sink,
        IPassiveCanDriver& driver) noexcept;

private:
    CaptureStatus ReadMonotonicTicks(IMonotonicClock& clock, std::uint64_t& ticks_out) noexcept;
    CaptureStatus QueueOrFlushFrame(
        const ovl::wire::FrameHeader& header,
        const std::uint8_t* payload,
        std::size_t payload_length,
        IByteSink& sink) noexcept;
    CaptureStatus FlushBatch(IByteSink& sink) noexcept;
    CaptureStatus EmitHeartbeat(
        std::uint64_t ticks,
        IByteSink& sink,
        const TwaiErrorCounters& twai_counters) noexcept;
    CaptureStatus EmitErrorFrame(
        std::uint64_t ticks,
        std::uint16_t error_code,
        std::uint16_t detail_code,
        IByteSink& sink) noexcept;
    CaptureStatus EmitDeviceStatus(
        std::uint64_t boot_id,
        std::uint64_t ticks,
        ovl::wire::DeviceState device_state,
        IByteSink& sink,
        const TwaiErrorCounters& twai_counters,
        std::uint32_t extra_unrecovered_drops = 0U) noexcept;
    CaptureStatus DrainRingBounded(
        IMonotonicClock& clock,
        IByteSink& sink,
        std::uint32_t max_frames,
        std::uint64_t max_elapsed_ticks,
        std::uint64_t entry_ticks,
        bool& hit_quantum_limit_out) noexcept;
    CaptureStatus LatchRuntimeFault(
        PassiveFaultReason reason,
        std::uint16_t wire_error_code,
        std::uint16_t wire_detail_code,
        CaptureStatus status_to_return,
        IMonotonicClock& clock,
        IByteSink& sink,
        const TwaiErrorCounters& twai_counters,
        std::uint32_t extra_unrecovered_drops = 0U) noexcept;
    void LatchStartupFault(
        PassiveFaultReason reason,
        IMonotonicClock& clock,
        IByteSink& sink) noexcept;
    void RefreshRingTelemetry() noexcept;

    PassiveCanSessionConfig config_{};
    CaptureState state_ = CaptureState::Idle;
    PassiveSessionPhase phase_ = PassiveSessionPhase::Idle;
    PassiveFaultReason fault_reason_ = PassiveFaultReason::None;
    PassiveCanSessionStats stats_{};
    TwaiErrorCounters last_twai_counters_{};

    SpscRingBuffer<CapturedCanFrame, kPassiveCanRingCapacity> ring_{};
    std::array<std::uint8_t, kPassiveCanBatchBufferBytes> batch_buffer_{};
    std::size_t batch_length_ = 0U;

    std::uint64_t next_transport_seq_ = 1ULL;
    std::uint64_t next_observation_seq_ = 1ULL;
    std::uint64_t last_emitted_ticks_ = 0ULL;
    std::uint64_t last_heartbeat_ticks_ = 0ULL;
    std::uint64_t last_sink_progress_ticks_ = 0ULL;
    bool worker_unquiesced_ = false;
};

}  // namespace ovl::firmware
