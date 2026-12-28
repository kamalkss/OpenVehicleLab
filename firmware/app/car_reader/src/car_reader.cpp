#include "ovl/car/car_reader.hpp"

#include <cstdio>
#include <cstring>

namespace ovl::car {
namespace {

constexpr std::uint32_t kFunctionalId11 = 0x7DFU;
constexpr std::uint32_t kReplyFirst11 = 0x7E8U;
constexpr std::uint32_t kReplyLast11 = 0x7EFU;
constexpr std::uint32_t kFunctionalId29 = 0x18DB33F1U;
constexpr std::uint32_t kReplyBase29 = 0x18DAF100U;
constexpr std::uint32_t kPhysicalBase29 = 0x18DA00F1U;

// Whether a reply's application bytes could answer this request.
bool Answers(const std::uint8_t* request, std::size_t request_length, const std::uint8_t* payload,
             std::size_t length) noexcept {
    if (length >= 3U && payload[0] == 0x7FU) {
        return payload[1] == request[0];
    }
    if (length < 1U || payload[0] != static_cast<std::uint8_t>(request[0] | 0x40U)) {
        return false;
    }
    // Modes 01 and 02 echo the parameter, so an older late reply cannot answer a different question.
    return request_length < 2U || (length >= 2U && payload[1] == request[1]);
}

int HexValue(char c) noexcept {
    if (c >= '0' && c <= '9') return c - '0';
    if (c >= 'A' && c <= 'F') return c - 'A' + 10;
    return -1;
}

const CarReadEntry* FindEntry(const char* text) noexcept {
    for (const CarReadEntry& entry : kCarReadTable) {
        if (std::strcmp(entry.request_hex, text) == 0) {
            return &entry;
        }
    }
    return nullptr;
}

// One fixed-size line, written by hand: this runs for every frame on a busy bus.
class Line {
public:
    void Text(const char* text) noexcept {
        while (*text != '\0') {
            Put(*text++);
        }
    }
    void Decimal(std::uint64_t value) noexcept {
        char digits[20];
        std::size_t count = 0U;
        do {
            digits[count++] = static_cast<char>('0' + value % 10U);
            value /= 10U;
        } while (value != 0U);
        while (count > 0U) {
            Put(digits[--count]);
        }
    }
    void Hex(std::uint32_t value, int digits) noexcept {
        while (digits > 0) {
            Put("0123456789ABCDEF"[(value >> (4 * --digits)) & 0x0FU]);
        }
    }
    const char* Data() const noexcept { return text_; }
    std::size_t Length() const noexcept { return length_; }

private:
    void Put(char c) noexcept {
        if (length_ < sizeof(text_)) {
            text_[length_++] = c;
        }
    }
    char text_[64];  // The longest line is 53: "B ", 20 digits, " E ", 8, " 8 ", 16, and the line end.
    std::size_t length_ = 0U;
};

}  // namespace

// Second, independent guard directly before the bus. It does not trust the table lookup above it.
bool IsReadOnlyRequest(const std::uint8_t* request, std::size_t length) noexcept {
    if (length == 0U) {
        return false;
    }
    switch (request[0]) {
        case 0x01U: return length == 2U;                          // One live value.
        case 0x02U: return length == 3U;                          // One stored freeze-frame value.
        case 0x03U: case 0x07U: case 0x0AU: return length == 1U;  // Fault code lists.
        case 0x06U: return length == 2U;                          // Monitor test results.
        case 0x09U:                                               // Named parts only: 02 is the VIN.
            return length == 2U && (request[1] == 0x00U || request[1] == 0x04U || request[1] == 0x06U ||
                                    request[1] == 0x08U || request[1] == 0x0AU || request[1] == 0x0BU);
        default: return false;
    }
}

CarReader::CarReader(ICarBus& bus, ICarBoard& board, ITextSink& sink, const CarReaderConfig& config) noexcept
    : bus_(bus), board_(board), sink_(sink), config_(config) {
    last_host_ms_ = board_.NowMs();
}

void CarReader::FeedByte(char value) noexcept {
    last_host_ms_ = board_.NowMs();
    if (phase_ != Phase::Idle) {
        return;  // One command at a time. The host waits for the prompt, so anything here is noise.
    }
    if (value == '\n' || value == ' ' || value == '\0') {
        return;
    }
    if (value == '\r') {
        if (line_overflow_) {
            Reply("?");
        } else if (line_length_ == 0U) {
            Prompt();
        } else {
            line_[line_length_] = '\0';
            HandleLine();
        }
        line_length_ = 0U;
        line_overflow_ = false;
        return;
    }
    if (line_length_ >= kMaxCommandLength) {
        line_overflow_ = true;
        return;
    }
    if (value >= 'a' && value <= 'z') {
        value = static_cast<char>(value - 'a' + 'A');
    }
    line_[line_length_++] = value;
}

void CarReader::HandleLine() noexcept {
    const char* text = line_.data();
    if (std::strcmp(text, "ATZ") == 0) {
        ResetSession();
        PrintIdentity();
        Prompt();
    } else if (std::strcmp(text, "ATI") == 0) {
        PrintIdentity();
        Prompt();
    } else if (std::strcmp(text, "ATE0") == 0 || std::strcmp(text, "ATL0") == 0 ||
               std::strcmp(text, "ATS1") == 0 || std::strcmp(text, "ATH1") == 0) {
        Reply("OK");  // These settings are fixed in this firmware.
    } else if (std::strcmp(text, "ATSP6") == 0) {
        SelectProtocol(false);
    } else if (std::strcmp(text, "ATSP7") == 0) {
        SelectProtocol(true);
    } else if (std::strcmp(text, "ATDPN") == 0) {
        Reply(state_ == ReaderState::Closed ? "0" : (extended_ ? "7" : "6"));
    } else if (std::strcmp(text, "OVLS") == 0) {
        PrintStatus();
        Prompt();
    } else if (std::strcmp(text, "OVLB1") == 0 || std::strcmp(text, "OVLB0") == 0) {  // Spaces are gone by now.
        SetForwarding(text[4] == '1');
    } else if (const CarReadEntry* entry = FindEntry(text)) {
        HandleRequest(*entry);
    } else {
        Reply("?");  // Includes ATSP0: this firmware never searches bus speeds.
    }
}

void CarReader::ResetSession() noexcept {
    bus_.Stop();
    state_ = ReaderState::Closed;
    fault_ = FaultReason::None;
    phase_ = Phase::Idle;
    responder_count_ = 0U;
    frames_seen_ = 0U;
    lost_frames_ = 0U;
    has_sent_ = false;
    blocked_ = {};
    answered_by_ = {};
    module_count_ = 0U;
    recent_ = {};
    next_recent_ = 0U;
    skipped_seen_ = 0U;
    forwarding_ = false;
    forwarded_ = 0U;
    lost_announced_ = 0U;
}

void CarReader::SelectProtocol(bool extended) noexcept {
    if (state_ != ReaderState::Closed) {
        Reply("?");  // Changing protocol needs a full reset first.
        return;
    }
    extended_ = extended;
    if (!bus_.StartListenOnly(extended)) {
        Latch(FaultReason::BusStart);
        Reply("CAN ERROR");
        return;
    }
    state_ = ReaderState::Listening;
    listening_since_ms_ = board_.NowMs();
    Reply("OK");
}

void CarReader::HandleRequest(const CarReadEntry& entry) noexcept {
    if (state_ == ReaderState::Faulted) {
        Reply("CAN ERROR");
        return;
    }
    if (state_ == ReaderState::Closed || !config_.allow_active || !board_.IsArmed()) {
        Reply("UNABLE TO CONNECT");
        return;
    }

    request_index_ = static_cast<std::size_t>(&entry - kCarReadTable);
    if (blocked_[request_index_]) {
        Reply("BLOCKED AFTER TIMEOUT");  // Nothing is sent.
        return;
    }

    request_length_ = std::strlen(entry.request_hex) / 2U;
    if (request_length_ == 0U || request_length_ > request_.size()) {
        Reply("?");
        return;
    }
    for (std::size_t i = 0U; i < request_length_; ++i) {
        const int hi = HexValue(entry.request_hex[i * 2U]);
        const int lo = HexValue(entry.request_hex[i * 2U + 1U]);
        if (hi < 0 || lo < 0) {
            Reply("?");
            return;
        }
        request_[i] = static_cast<std::uint8_t>((hi << 4) | lo);
    }
    if (!IsReadOnlyRequest(request_.data(), request_length_)) {
        Reply("?");
        return;
    }
    phase_ = state_ == ReaderState::Active ? Phase::WaitGap : Phase::WaitListen;
}

void CarReader::Poll() noexcept {
    const std::uint64_t now = board_.NowMs();

    CanFrame frame{};
    // Bounded per call so a busy bus cannot starve the checks below.
    for (int i = 0; i < 64 && bus_.Receive(frame); ++i) {
        ++frames_seen_;
        if (forwarding_) {
            ForwardFrame(frame);  // Before the reply it may belong to, so the two lines never mix.
            if (state_ == ReaderState::Faulted) {
                break;
            }
        }
        NoteLateReply(frame);
        if (phase_ == Phase::WaitReplies) {
            HandleFrame(frame);
        }
        if (state_ == ReaderState::Faulted) {
            break;
        }
    }

    if (state_ == ReaderState::Listening || state_ == ReaderState::Active) {
        if (!CheckBusHealth()) {
            return;
        }
        if (!board_.HostConnected()) {
            Latch(FaultReason::HostLost);
            return;
        }
    }
    if (state_ == ReaderState::Active) {
        if (!board_.IsArmed()) {
            Latch(FaultReason::ArmReleased);
            return;
        }
        if (phase_ == Phase::Idle && now - last_host_ms_ >= config_.host_idle_limit_ms) {
            // Quiet host: stop acknowledging traffic. The next approved request listens first, then goes active again.
            if (!RestartBus(false)) {
                Latch(FaultReason::BusStart);
                return;
            }
            if (state_ == ReaderState::Faulted) {
                return;
            }
            state_ = ReaderState::Listening;
            listening_since_ms_ = now;
        }
    }

    switch (phase_) {
        case Phase::Idle:
            break;
        case Phase::WaitListen:
            if (now - listening_since_ms_ >= config_.listen_before_active_ms) {
                if (!board_.IsArmed()) {
                    phase_ = Phase::Idle;
                    Reply("UNABLE TO CONNECT");
                    break;
                }
                if (!RestartBus(true)) {
                    Latch(FaultReason::BusStart);
                    break;
                }
                if (state_ == ReaderState::Faulted) {
                    break;  // The host vanished while the gap was printed.
                }
                state_ = ReaderState::Active;
                phase_ = Phase::WaitGap;
            }
            break;
        case Phase::WaitGap:
            if (blocked_[request_index_]) {
                phase_ = Phase::Idle;  // A late reply to it turned up while it was waiting its turn.
                Reply("BLOCKED AFTER TIMEOUT");
            } else if ((!has_sent_ || now - last_request_ms_ >= config_.min_request_gap_ms) && !SentTooRecently(now)) {
                BeginSend();
            }
            break;
        case Phase::WaitReplies: {
            bool open = now < request_deadline_ms_;
            for (std::size_t i = 0U; i < responder_count_; ++i) {
                const Responder& r = responders_[i];
                open = open || ((r.assembling || r.pending) && now < r.deadline_ms);
            }
            if (!open || now >= exchange_limit_ms_) {
                FinishExchange();
            }
            break;
        }
    }
}

void CarReader::BeginSend() noexcept {
    const std::uint64_t now = board_.NowMs();
    CanFrame frame{};
    frame.id = extended_ ? kFunctionalId29 : kFunctionalId11;
    frame.extended = extended_;
    frame.length = 8U;
    frame.data[0] = static_cast<std::uint8_t>(request_length_);
    std::memcpy(&frame.data[1], request_.data(), request_length_);

    responder_count_ = 0U;
    recent_[next_recent_] = RecentSend{now, request_index_, request_, request_length_};
    next_recent_ = (next_recent_ + 1U) % recent_.size();
    has_sent_ = true;
    last_request_ms_ = now;
    request_deadline_ms_ = now + config_.reply_window_ms;
    exchange_limit_ms_ = now + config_.total_exchange_limit_ms;
    phase_ = Phase::WaitReplies;
    if (!IsReadOnlyRequest(&frame.data[1], frame.data[0]) || !Send(frame)) {
        Latch(FaultReason::TransmitFailed);
    }
}

bool CarReader::IsReplyId(const CanFrame& frame) const noexcept {
    if (frame.extended != extended_) {
        return false;
    }
    return extended_ ? (frame.id & 0x1FFFFF00U) == kReplyBase29
                     : frame.id >= kReplyFirst11 && frame.id <= kReplyLast11;
}

bool CarReader::MatchesRequest(const std::uint8_t* payload, std::size_t length) const noexcept {
    return Answers(request_.data(), request_length_, payload, length);
}

// A reply that the open exchange does not take, but that answers a recent request, is that request's late reply.
void CarReader::NoteLateReply(const CanFrame& frame) noexcept {
    if (!IsReplyId(frame) || frame.length < 2U || frame.length > 8U) {
        return;
    }
    const std::uint8_t kind = static_cast<std::uint8_t>(frame.data[0] & 0xF0U);
    const std::uint8_t* payload = &frame.data[1];
    std::size_t length = frame.data[0];
    if (kind == 0x10U && frame.length == 8U) {  // The first frame of a long reply.
        payload = &frame.data[2];
        length = 6U;
    } else if (kind != 0x00U || length == 0U || length + 1U > frame.length) {
        return;
    }
    if (phase_ == Phase::WaitReplies && MatchesRequest(payload, length)) {
        return;
    }
    const std::uint64_t now = board_.NowMs();
    for (const RecentSend& sent : recent_) {
        if (sent.length > 0U && now - sent.sent_ms <= config_.same_request_gap_ms &&
            Answers(sent.request.data(), sent.length, payload, length)) {
            blocked_[sent.index] = true;
        }
    }
}

bool CarReader::SentTooRecently(std::uint64_t now) const noexcept {
    for (const RecentSend& sent : recent_) {
        if (sent.length > 0U && sent.index == request_index_ && now - sent.sent_ms < config_.same_request_gap_ms) {
            return true;
        }
    }
    return false;
}

// This module's bit in answered_by_, or zero when there is no room to remember it.
std::uint16_t CarReader::ModuleBit(std::uint32_t id) noexcept {
    std::size_t i = 0U;
    while (i < module_count_ && modules_[i] != id) {
        ++i;
    }
    if (i == module_count_) {
        if (module_count_ >= modules_.size()) {
            return 0U;
        }
        modules_[module_count_++] = id;
    }
    return static_cast<std::uint16_t>(1U << i);
}

CarReader::Responder* CarReader::FindResponder(std::uint32_t id, bool create) noexcept {
    for (std::size_t i = 0U; i < responder_count_; ++i) {
        if (responders_[i].id == id) {
            return &responders_[i];
        }
    }
    if (!create || responder_count_ >= responders_.size()) {
        return nullptr;
    }
    Responder& r = responders_[responder_count_++];
    r = Responder{};
    r.id = id;
    return &r;
}

void CarReader::HandleFrame(const CanFrame& frame) noexcept {
    if (!IsReplyId(frame) || frame.length < 2U || frame.length > 8U) {
        return;
    }
    const std::uint64_t now = board_.NowMs();
    const std::uint8_t kind = static_cast<std::uint8_t>(frame.data[0] & 0xF0U);

    if (kind == 0x00U) {
        const std::size_t length = frame.data[0];
        if (length == 0U || length + 1U > frame.length || !MatchesRequest(&frame.data[1], length)) {
            return;
        }
        Responder* r = FindResponder(frame.id, true);
        if (r == nullptr) {
            Latch(FaultReason::FramesLost);  // More modules answered than can be tracked: never drop one silently.
            return;
        }
        if (frame.data[1] == 0x7FU && length >= 3U && frame.data[3] == 0x78U) {
            r->pending = true;
            r->pending_frame = frame;
            r->deadline_ms = now + config_.pending_reply_window_ms;
            return;
        }
        r->pending = false;
        r->answered = true;
        PrintFrame(frame);
        return;
    }

    if (kind == 0x10U) {
        const std::uint16_t total =
            static_cast<std::uint16_t>(((frame.data[0] & 0x0FU) << 8U) | frame.data[1]);
        if (frame.length < 8U || total < 8U || !MatchesRequest(&frame.data[2], 6U)) {
            return;
        }
        Responder* r = FindResponder(frame.id, true);
        if (r == nullptr) {
            Latch(FaultReason::FramesLost);
            return;
        }
        r->pending = false;
        r->answered = true;
        PrintFrame(frame);
        if (state_ != ReaderState::Active) {
            return;  // The host vanished while printing; the bus is already stopped.
        }
        // Without flow control the first frame stays alone, and the host reports the reply as truncated.
        if (!config_.allow_flow_control || total > kMaxReplyBytes || r->assembling) {
            return;
        }
        r->assembling = true;
        r->remaining = static_cast<std::uint16_t>(total - 6U);
        r->next_sequence = 1U;
        r->deadline_ms = now + config_.consecutive_frame_timeout_ms;
        if (!SendFlowControl(frame.id)) {
            Latch(FaultReason::TransmitFailed);
        }
        return;
    }

    if (kind == 0x20U) {
        Responder* r = FindResponder(frame.id, false);
        if (r == nullptr || !r->assembling) {
            return;
        }
        PrintFrame(frame);  // Printed even when out of order, so the host sees and rejects the damaged reply.
        if ((frame.data[0] & 0x0FU) != r->next_sequence) {
            r->assembling = false;
            return;
        }
        const std::uint16_t carried = static_cast<std::uint16_t>(frame.length - 1U);
        r->remaining = r->remaining > carried ? static_cast<std::uint16_t>(r->remaining - carried) : 0U;
        r->next_sequence = static_cast<std::uint8_t>((r->next_sequence + 1U) & 0x0FU);
        r->deadline_ms = now + config_.consecutive_frame_timeout_ms;
        r->assembling = r->remaining > 0U;
    }
}

// Tries again only when the frame lost its turn, because then nothing was sent. A real failure is never repeated.
bool CarReader::Send(const CanFrame& frame) noexcept {
    const std::uint64_t start = board_.NowMs();
    for (int attempt = 0; attempt < 200; ++attempt) {
        const SendResult result = bus_.SendOnce(frame);
        if (result != SendResult::LostTurn) {
            return result == SendResult::Sent;
        }
        if (board_.NowMs() - start >= config_.send_turn_limit_ms) {
            break;
        }
    }
    return false;
}

bool CarReader::SendFlowControl(std::uint32_t reply_id) noexcept {
    CanFrame frame{};
    frame.extended = extended_;
    frame.id = extended_ ? (kPhysicalBase29 | ((reply_id & 0xFFU) << 8U)) : reply_id - 8U;
    frame.length = 8U;
    frame.data[0] = 0x30U;  // Continue to send, no block limit, 5 ms between frames.
    frame.data[1] = 0x00U;
    frame.data[2] = 0x05U;
    return Send(frame);
}

void CarReader::FinishExchange() noexcept {
    last_host_ms_ = board_.NowMs();  // The host was waiting for us, not idle.
    bool any = false;
    bool unfinished = false;
    std::uint16_t answered = 0U;
    for (std::size_t i = 0U; i < responder_count_; ++i) {
        // A damaged reply has stopped assembling by now; only one that simply never ended counts here.
        unfinished = unfinished || responders_[i].pending || responders_[i].assembling;
        if (responders_[i].pending) {
            PrintFrame(responders_[i].pending_frame);  // Asked us to wait and never finished: report that, not silence.
        }
        const std::uint16_t bit = ModuleBit(responders_[i].id);
        unfinished = unfinished || bit == 0U;  // One that cannot be remembered could not be missed next time.
        answered = static_cast<std::uint16_t>(answered | bit);
        any = true;
    }
    phase_ = Phase::Idle;
    // A module that answered this before and did not now may still be about to.
    const bool missing = (answered_by_[request_index_] & ~answered) != 0;
    if (!any || unfinished || missing) {
        blocked_[request_index_] = true;
    }
    answered_by_[request_index_] = static_cast<std::uint16_t>(answered_by_[request_index_] | answered);
    if (!any) {
        Print("NO DATA\r");
    }
    Prompt();
}

bool CarReader::CheckBusHealth() noexcept {
    const BusHealth health = bus_.Health();
    if (health.valid) {
        // Kept for OVLS: stopping the bus clears the controller's own counts. Any lost frame ends the session below,
        // so this adds it once.
        lost_frames_ += health.lost_frames;
        if (forwarding_) {
            lost_frames_ += health.skipped_frames - skipped_seen_;
        }
        skipped_seen_ = health.skipped_frames;
        AnnounceLoss();
        if (state_ == ReaderState::Faulted) {
            return false;
        }
    }
    if (!health.valid || health.bus_off || health.bus_errors > 0U) {
        Latch(FaultReason::BusError);
        return false;
    }
    if (health.failed_transmits > 0U) {
        Latch(FaultReason::TransmitFailed);
        return false;
    }
    if (health.lost_frames > 0U) {
        Latch(FaultReason::FramesLost);
        return false;
    }
    return true;
}

void CarReader::Latch(FaultReason reason) noexcept {
    bus_.Stop();
    state_ = ReaderState::Faulted;
    fault_ = reason;
    if (reason == FaultReason::HostLost) {
        forwarding_ = false;  // Nobody to tell, and writing could block.
    }
    EndForwarding();
    if (phase_ != Phase::Idle) {
        phase_ = Phase::Idle;
        Reply("CAN ERROR");
    }
}

void CarReader::PrintIdentity() noexcept {
    char text[96];
    (void)std::snprintf(text, sizeof(text), "OVL-CAR-READER 1 TABLE %08lX ACTIVE %d FLOW %d\r",
                        static_cast<unsigned long>(kCarReadTableChecksum),
                        config_.allow_active ? 1 : 0, config_.allow_flow_control ? 1 : 0);
    Print(text);
}

void CarReader::PrintStatus() noexcept {
    static constexpr const char* kStates[] = {"CLOSED", "LISTEN", "ACTIVE", "FAULT"};
    static constexpr const char* kFaults[] = {"NONE", "BUS-START", "BUS-ERROR", "FRAMES-LOST",
                                              "TX-FAILED", "ARM-OFF", "HOST-LOST"};
    char text[96];
    (void)std::snprintf(text, sizeof(text), "STATE %s FAULT %s ARM %d FRAMES %lu LOST %lu\r",
                        kStates[static_cast<std::size_t>(state_)], kFaults[static_cast<std::size_t>(fault_)],
                        board_.IsArmed() ? 1 : 0, static_cast<unsigned long>(frames_seen_),
                        static_cast<unsigned long>(lost_frames_));
    Print(text);
}

void CarReader::PrintFrame(const CanFrame& frame) noexcept {
    Line line;
    line.Hex(frame.id, frame.extended ? 8 : 3);
    for (std::size_t i = 0U; i < frame.length; ++i) {
        line.Text(" ");
        line.Hex(frame.data[i], 2);
    }
    line.Text("\r");
    (void)Write(line.Data(), line.Length());
}

void CarReader::SetForwarding(bool on) noexcept {
    if (state_ == ReaderState::Faulted) {
        Reply("CAN ERROR");
        return;
    }
    if (on && !forwarding_) {
        forwarding_ = true;
        forwarded_ = 0U;
        lost_announced_ = lost_frames_;
    } else if (!on) {
        EndForwarding();
    }
    Reply("OK");
}

void CarReader::ForwardFrame(const CanFrame& frame) noexcept {
    Line line;
    line.Text("B ");
    line.Decimal(board_.NowMs());
    line.Text(frame.extended ? " E " : " S ");
    line.Hex(frame.id, frame.extended ? 8 : 3);
    line.Text(" ");
    line.Decimal(frame.length);
    if (frame.length > 0U) {
        line.Text(" ");
    }
    for (std::size_t i = 0U; i < frame.length; ++i) {
        line.Hex(frame.data[i], 2);
    }
    line.Text("\r");
    if (Write(line.Data(), line.Length())) {
        ++forwarded_;
    } else {
        ++lost_frames_;
    }
}

void CarReader::AnnounceLoss() noexcept {
    if (!forwarding_ || lost_frames_ == lost_announced_) {
        return;
    }
    lost_announced_ = lost_frames_;
    Line line;
    line.Text("B ");
    line.Decimal(board_.NowMs());
    line.Text(" LOST ");
    line.Decimal(lost_frames_);
    line.Text("\r");
    (void)Write(line.Data(), line.Length());
}

void CarReader::EndForwarding() noexcept {
    if (!forwarding_) {
        return;
    }
    AnnounceLoss();
    if (!forwarding_) {
        return;  // The host vanished while the loss was printed.
    }
    forwarding_ = false;
    Line line;
    line.Text("B ");
    line.Decimal(board_.NowMs());
    line.Text(" END ");
    line.Decimal(forwarded_);
    line.Text("\r");
    (void)Write(line.Data(), line.Length());
}

// Frames that arrive while the controller restarts are never seen, so a recording is told about it.
bool CarReader::RestartBus(bool active) noexcept {
    bus_.Stop();
    skipped_seen_ = 0U;
    if (!(active ? bus_.StartActive(extended_) : bus_.StartListenOnly(extended_))) {
        return false;
    }
    if (forwarding_) {
        Line line;
        line.Text("B ");
        line.Decimal(board_.NowMs());
        line.Text(" GAP\r");
        (void)Write(line.Data(), line.Length());
    }
    return true;
}

void CarReader::Reply(const char* text) noexcept {
    Print(text);
    Print("\r");
    Prompt();
}

void CarReader::Prompt() noexcept { Print("\r>"); }

void CarReader::Print(const char* text) noexcept { (void)Write(text, std::strlen(text)); }

bool CarReader::Write(const char* text, std::size_t length) noexcept {
    if (sink_.Write(text, length)) {
        return true;
    }
    if (state_ == ReaderState::Listening || state_ == ReaderState::Active) {
        // The host stopped reading: go silent now and stay silent until it resets us.
        bus_.Stop();
        state_ = ReaderState::Faulted;
        fault_ = FaultReason::HostLost;
        phase_ = Phase::Idle;
        forwarding_ = false;
    }
    return false;
}

}  // namespace ovl::car
