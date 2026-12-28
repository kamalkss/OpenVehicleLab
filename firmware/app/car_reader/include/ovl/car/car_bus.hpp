#pragma once

#include <array>
#include <cstddef>
#include <cstdint>

namespace ovl::car {

// Classical CAN data frame. Remote frames are never produced and are dropped by the platform layer.
struct CanFrame {
    std::uint32_t id = 0U;
    bool extended = false;
    std::uint8_t length = 0U;
    std::array<std::uint8_t, 8> data{};
};

// Snapshot of controller health since the bus was last started. Any non-zero loss or error latches a fault.
struct BusHealth {
    bool valid = false;
    bool bus_off = false;
    std::uint32_t bus_errors = 0U;
    std::uint32_t lost_frames = 0U;
    std::uint32_t failed_transmits = 0U;  // Excludes lost turns.
    std::uint32_t skipped_frames = 0U;    // Received, but of a kind CanFrame cannot hold (remote or odd length).
};

enum class SendResult : std::uint8_t {
    Sent,
    LostTurn,  // Lost arbitration to a more urgent frame. Normal on a busy bus; no request reached it.
    Failed,    // Error, missing acknowledgement or timeout.
};

// The only route to the CAN controller. There is deliberately no "send anything" path outside CarReader.
class ICarBus {
public:
    virtual ~ICarBus() = default;
    // Receive only: no data frames, no acknowledgements, no error frames.
    virtual bool StartListenOnly(bool extended_ids) noexcept = 0;
    // Leaves listen-only mode. From here the node also acknowledges other traffic, as every CAN node does.
    virtual bool StartActive(bool extended_ids) noexcept = 0;
    virtual void Stop() noexcept = 0;
    // One attempt, no automatic retransmission. Returns only once the attempt has ended.
    virtual SendResult SendOnce(const CanFrame& frame) noexcept = 0;
    virtual bool Receive(CanFrame& frame) noexcept = 0;
    virtual BusHealth Health() noexcept = 0;
};

class ICarBoard {
public:
    virtual ~ICarBoard() = default;
    virtual std::uint64_t NowMs() noexcept = 0;
    // True only while the physical ARM switch is closed.
    virtual bool IsArmed() noexcept = 0;
    virtual bool HostConnected() noexcept = 0;
};

class ITextSink {
public:
    virtual ~ITextSink() = default;
    virtual bool Write(const char* text, std::size_t length) noexcept = 0;
};

}  // namespace ovl::car
