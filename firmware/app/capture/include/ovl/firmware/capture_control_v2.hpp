#pragma once

#include <array>
#include <cstddef>
#include <cstdint>

namespace ovl::firmware {

inline constexpr std::size_t kCaptureControlV2FrameBytes = 12U;

enum class CaptureControlV2Opcode : std::uint8_t {
    None = 0x00,
    StartSyntheticCapture = 0x01,
    StartPassiveCanListenOnly = 0x02,
    StopCapture = 0x03,
    StatusPing = 0x04,
};

enum class CanBitrateCode : std::uint8_t {
    None = 0,
    Kbps125 = 1,
    Kbps250 = 2,
    Kbps500 = 3,
    Kbps1000 = 4,
};

enum class CaptureControlV2ParseStatus : std::uint8_t {
    Pending = 0,
    CommandReady = 1,
    IgnoredInvalid = 2,
};

struct CaptureControlV2Command {
    CaptureControlV2Opcode opcode = CaptureControlV2Opcode::None;
    CanBitrateCode bitrate_code = CanBitrateCode::None;
    std::uint8_t bus_id = 0U;
};

/// Bounded, zero-heap incremental parser for OVL-CAPTURE-CONTROL-2 (12-byte LE + CRC-32C).
/// Strictly closed opcode allowlist: zero CAN TX, GPIO, or arbitrary payload capability.
class CaptureControlV2Parser final {
public:
    CaptureControlV2ParseStatus FeedByte(std::uint8_t byte, CaptureControlV2Command& cmd_out) noexcept;
    void Reset() noexcept;

private:
    void Resynchronize() noexcept;

    std::array<std::uint8_t, kCaptureControlV2FrameBytes> buffer_{};
    std::size_t buffered_length_ = 0U;
};

}  // namespace ovl::firmware
