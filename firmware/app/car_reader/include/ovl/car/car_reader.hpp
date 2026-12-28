#pragma once

#include <array>
#include <cstddef>
#include <cstdint>

#include "ovl/car/car_bus.hpp"
#include "ovl/car_read_table.hpp"

namespace ovl::car {

// Build-time permissions. Both default to off, so an ordinary build can listen but never transmit.
struct CarReaderConfig {
    bool allow_active = false;        // Owner decision D-1 / ADR 0004.
    bool allow_flow_control = false;  // Owner decision D-3 / ADR 0004 (needed for replies longer than 7 bytes).
    std::uint32_t listen_before_active_ms = 1000U;
    std::uint32_t reply_window_ms = 120U;
    std::uint32_t min_request_gap_ms = 100U;
    std::uint32_t same_request_gap_ms = 500U;  // Time in which a late reply is still seen before the same question.
    std::uint32_t consecutive_frame_timeout_ms = 1000U;
    std::uint32_t pending_reply_window_ms = 5000U;  // After NRC 0x78 "please wait".
    std::uint32_t total_exchange_limit_ms = 6000U;
    std::uint32_t host_idle_limit_ms = 5000U;       // Falls back to listen-only.
    std::uint32_t send_turn_limit_ms = 50U;         // How long to keep waiting for a free moment on a busy bus.
};

enum class ReaderState : std::uint8_t {
    Closed,       // No protocol selected; CAN controller stopped.
    Listening,    // Listen-only.
    Active,       // May send approved requests.
    Faulted,      // Silent until ATZ. Never re-arms itself.
};

enum class FaultReason : std::uint8_t {
    None,
    BusStart,
    BusError,
    FramesLost,
    TransmitFailed,
    ArmReleased,
    HostLost,
};

// True only for a read service at its exact request length. Checked again just before anything goes on the bus.
bool IsReadOnlyRequest(const std::uint8_t* request, std::size_t length) noexcept;

// Car-side diagnostic reader. Speaks a closed subset of the ELM327 text dialect on the host side and sends only the
// requests compiled into kCarReadTable on the CAN side. The host can never supply CAN identifiers or frame bytes.
//
// After "OVLB 1" it also forwards every received frame, in every mode, until "OVLB 0" or a reset. This never sends
// anything on the bus. Each line is written whole, never inside a reply line, and starts with "B " and this board's
// clock in milliseconds, read when the frame left the receive queue:
//   B <ms> <S|E> <id> <length> <data>   One frame: 11-bit (3 hex digits) or 29-bit (8). No data field at length 0.
//   B <ms> LOST <n>                     Running total of frames received but not forwarded.
//   B <ms> GAP                          The controller restarted; an unknown number of frames was missed.
//   B <ms> END <n>                      Forwarding stopped after n frame lines, by request or by a fault.
class CarReader {
public:
    CarReader(ICarBus& bus, ICarBoard& board, ITextSink& sink, const CarReaderConfig& config) noexcept;

    void FeedByte(char value) noexcept;
    void Poll() noexcept;

    ReaderState State() const noexcept { return state_; }
    FaultReason Fault() const noexcept { return fault_; }
    bool Busy() const noexcept { return phase_ != Phase::Idle; }
    // True while the platform heartbeat may hold the transceiver out of silent mode.
    bool TransmitPermitted() const noexcept { return state_ == ReaderState::Active; }

    static constexpr std::size_t kMaxCommandLength = 16U;
    static constexpr std::size_t kMaxResponders = 8U;
    static constexpr std::uint16_t kMaxReplyBytes = 256U;
    static constexpr std::size_t kMaxModules = 16U;     // Modules remembered in one session.
    static constexpr std::size_t kMaxRecentSends = 8U;  // More than fit in same_request_gap_ms at the normal pace.

private:
    enum class Phase : std::uint8_t { Idle, WaitListen, WaitGap, WaitReplies };

    struct Responder {
        std::uint32_t id = 0U;
        std::uint16_t remaining = 0U;       // Bytes still expected in a long reply.
        std::uint8_t next_sequence = 0U;
        bool assembling = false;
        bool pending = false;               // Last answer was "please wait".
        bool answered = false;
        std::uint64_t deadline_ms = 0U;
        CanFrame pending_frame{};
    };

    struct RecentSend {
        std::uint64_t sent_ms = 0U;
        std::size_t index = 0U;  // In kCarReadTable.
        std::array<std::uint8_t, 7> request{};
        std::size_t length = 0U;  // Zero: unused.
    };

    void HandleLine() noexcept;
    void HandleRequest(const CarReadEntry& entry) noexcept;
    void BeginSend() noexcept;
    void HandleFrame(const CanFrame& frame) noexcept;
    void FinishExchange() noexcept;
    void Latch(FaultReason reason) noexcept;
    bool CheckBusHealth() noexcept;
    bool IsReplyId(const CanFrame& frame) const noexcept;
    bool MatchesRequest(const std::uint8_t* payload, std::size_t length) const noexcept;
    void NoteLateReply(const CanFrame& frame) noexcept;
    bool SentTooRecently(std::uint64_t now) const noexcept;
    std::uint16_t ModuleBit(std::uint32_t id) noexcept;
    Responder* FindResponder(std::uint32_t id, bool create) noexcept;
    bool Send(const CanFrame& frame) noexcept;
    bool SendFlowControl(std::uint32_t reply_id) noexcept;
    void ResetSession() noexcept;
    void SelectProtocol(bool extended) noexcept;
    void PrintFrame(const CanFrame& frame) noexcept;
    void SetForwarding(bool on) noexcept;
    void ForwardFrame(const CanFrame& frame) noexcept;
    void AnnounceLoss() noexcept;
    void EndForwarding() noexcept;
    bool RestartBus(bool active) noexcept;
    void PrintIdentity() noexcept;
    void PrintStatus() noexcept;
    void Reply(const char* text) noexcept;
    void Print(const char* text) noexcept;
    bool Write(const char* text, std::size_t length) noexcept;
    void Prompt() noexcept;

    ICarBus& bus_;
    ICarBoard& board_;
    ITextSink& sink_;
    CarReaderConfig config_;

    std::array<char, kMaxCommandLength + 1U> line_{};
    std::size_t line_length_ = 0U;
    bool line_overflow_ = false;

    ReaderState state_ = ReaderState::Closed;
    FaultReason fault_ = FaultReason::None;
    Phase phase_ = Phase::Idle;
    bool extended_ = false;
    std::uint64_t listening_since_ms_ = 0U;
    std::uint64_t last_request_ms_ = 0U;
    std::uint64_t last_host_ms_ = 0U;
    std::uint64_t request_deadline_ms_ = 0U;
    std::uint64_t exchange_limit_ms_ = 0U;
    bool has_sent_ = false;
    std::uint32_t frames_seen_ = 0U;
    std::uint32_t lost_frames_ = 0U;
    std::uint32_t skipped_seen_ = 0U;     // Controller's own count, already dealt with.
    bool forwarding_ = false;
    std::uint32_t forwarded_ = 0U;
    std::uint32_t lost_announced_ = 0U;

    std::array<std::uint8_t, 7> request_{};
    std::size_t request_length_ = 0U;
    std::array<Responder, kMaxResponders> responders_{};
    std::size_t responder_count_ = 0U;
    // Requests that once got no complete answer. A late answer to them could pass for the answer to a repeat,
    // so they are not sent again until the operator resets the session (ADR 0004 point 8).
    std::array<bool, kCarReadTableCount> blocked_{};
    std::size_t request_index_ = 0U;
    // Which modules have answered each request, so that a missing one is noticed. Bits follow modules_.
    std::array<std::uint16_t, kCarReadTableCount> answered_by_{};
    std::array<std::uint32_t, kMaxModules> modules_{};
    std::size_t module_count_ = 0U;
    std::array<RecentSend, kMaxRecentSends> recent_{};
    std::size_t next_recent_ = 0U;
};

}  // namespace ovl::car
