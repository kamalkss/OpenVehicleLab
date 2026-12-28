#pragma once

#include <array>
#include <cstddef>
#include <cstdint>

namespace ovl::firmware {

inline constexpr std::size_t kCaptureTriggerFrameBytes = 10U;

enum class CaptureTriggerResult : std::uint8_t {
    Pending = 0,
    StartCapture = 1,
    RejectedRepeated = 2,
    IgnoredInvalid = 3,
};

/// Fixed-size parser and one-shot gate for OVL-SYNTHETIC-CONTROL-1.
/// Single-owner; accepts no command except one checksummed StartSyntheticCapture request.
class CaptureTriggerGate final {
public:
    CaptureTriggerResult FeedByte(std::uint8_t byte) noexcept;
    bool HasTriggered() const noexcept { return triggered_; }

private:
    void Resynchronize() noexcept;

    std::array<std::uint8_t, kCaptureTriggerFrameBytes> buffer_{};
    std::size_t buffered_length_ = 0U;
    bool triggered_ = false;
};

}  // namespace ovl::firmware
