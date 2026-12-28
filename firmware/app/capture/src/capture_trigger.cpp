#include "ovl/firmware/capture_trigger.hpp"

#include "ovl/crc32c.hpp"

namespace ovl::firmware {
namespace {

constexpr std::array<std::uint8_t, 4U> kMagic{'O', 'V', 'L', 'C'};
constexpr std::uint8_t kProtocolVersion = 1U;
constexpr std::uint8_t kStartSyntheticCapture = 1U;
constexpr std::size_t kCrcOffset = 6U;

bool IsValidFrame(const std::array<std::uint8_t, kCaptureTriggerFrameBytes>& frame) noexcept {
    if (frame[4] != kProtocolVersion || frame[5] != kStartSyntheticCapture) {
        return false;
    }

    const std::uint32_t expected = ovl::wire::ComputeCrc32C(frame.data(), kCrcOffset);
    const std::uint32_t received =
        static_cast<std::uint32_t>(frame[6]) |
        (static_cast<std::uint32_t>(frame[7]) << 8U) |
        (static_cast<std::uint32_t>(frame[8]) << 16U) |
        (static_cast<std::uint32_t>(frame[9]) << 24U);
    return received == expected;
}

}  // namespace

CaptureTriggerResult CaptureTriggerGate::FeedByte(std::uint8_t byte) noexcept {
    if (buffered_length_ < kMagic.size()) {
        if (byte == kMagic[buffered_length_]) {
            buffer_[buffered_length_++] = byte;
        } else {
            buffered_length_ = byte == kMagic[0] ? 1U : 0U;
            if (buffered_length_ == 1U) {
                buffer_[0] = byte;
            }
        }
        return CaptureTriggerResult::Pending;
    }

    buffer_[buffered_length_++] = byte;
    if (buffered_length_ < buffer_.size()) {
        return CaptureTriggerResult::Pending;
    }

    const bool valid = IsValidFrame(buffer_);
    Resynchronize();
    if (!valid) {
        return CaptureTriggerResult::IgnoredInvalid;
    }

    if (triggered_) {
        return CaptureTriggerResult::RejectedRepeated;
    }

    triggered_ = true;
    return CaptureTriggerResult::StartCapture;
}

void CaptureTriggerGate::Resynchronize() noexcept {
    for (std::size_t suffix_offset = 1U; suffix_offset < buffer_.size(); ++suffix_offset) {
        const std::size_t suffix_length = buffer_.size() - suffix_offset;
        const std::size_t compare_length = suffix_length < kMagic.size() ? suffix_length : kMagic.size();
        bool matches = true;
        for (std::size_t i = 0U; i < compare_length; ++i) {
            if (buffer_[suffix_offset + i] != kMagic[i]) {
                matches = false;
                break;
            }
        }

        if (matches) {
            for (std::size_t i = 0U; i < suffix_length; ++i) {
                buffer_[i] = buffer_[suffix_offset + i];
            }
            buffered_length_ = suffix_length;
            return;
        }
    }
    buffered_length_ = 0U;
}

}  // namespace ovl::firmware
