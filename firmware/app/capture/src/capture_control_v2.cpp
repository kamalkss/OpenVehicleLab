#include "ovl/firmware/capture_control_v2.hpp"

#include "ovl/crc32c.hpp"

namespace ovl::firmware {

namespace {

constexpr std::array<std::uint8_t, 4> kControlMagic = {'O', 'V', 'L', 'C'};
constexpr std::uint8_t kControlVersion2 = 0x02U;

std::uint32_t ReadU32Le(const std::uint8_t* src) noexcept {
    return static_cast<std::uint32_t>(src[0]) |
           (static_cast<std::uint32_t>(src[1]) << 8U) |
           (static_cast<std::uint32_t>(src[2]) << 16U) |
           (static_cast<std::uint32_t>(src[3]) << 24U);
}

bool ValidateAndExtractCommand(
    const std::array<std::uint8_t, kCaptureControlV2FrameBytes>& frame,
    CaptureControlV2Command& cmd_out) noexcept {
    if (frame[0] != kControlMagic[0] || frame[1] != kControlMagic[1] ||
        frame[2] != kControlMagic[2] || frame[3] != kControlMagic[3]) {
        return false;
    }

    if (frame[4] != kControlVersion2) {
        return false;
    }

    const std::uint32_t expected_crc = ovl::wire::ComputeCrc32C(frame.data(), 8U);
    const std::uint32_t actual_crc = ReadU32Le(frame.data() + 8);
    if (actual_crc != expected_crc) {
        return false;
    }

    const std::uint8_t raw_opcode = frame[5];
    const std::uint8_t raw_arg0 = frame[6];
    const std::uint8_t raw_arg1 = frame[7];

    switch (raw_opcode) {
        case static_cast<std::uint8_t>(CaptureControlV2Opcode::StartSyntheticCapture):
        case static_cast<std::uint8_t>(CaptureControlV2Opcode::StopCapture):
        case static_cast<std::uint8_t>(CaptureControlV2Opcode::StatusPing):
            if (raw_arg0 != 0U || raw_arg1 != 0U) {
                return false;
            }
            cmd_out.opcode = static_cast<CaptureControlV2Opcode>(raw_opcode);
            cmd_out.bitrate_code = CanBitrateCode::None;
            cmd_out.bus_id = 0U;
            return true;

        case static_cast<std::uint8_t>(CaptureControlV2Opcode::StartPassiveCanListenOnly):
            if (raw_arg0 < static_cast<std::uint8_t>(CanBitrateCode::Kbps125) ||
                raw_arg0 > static_cast<std::uint8_t>(CanBitrateCode::Kbps1000) ||
                raw_arg1 == 0U) {
                return false;
            }
            cmd_out.opcode = CaptureControlV2Opcode::StartPassiveCanListenOnly;
            cmd_out.bitrate_code = static_cast<CanBitrateCode>(raw_arg0);
            cmd_out.bus_id = raw_arg1;
            return true;

        default:
            return false;
    }
}

}  // namespace

void CaptureControlV2Parser::Reset() noexcept {
    buffered_length_ = 0U;
}

CaptureControlV2ParseStatus CaptureControlV2Parser::FeedByte(
    std::uint8_t byte,
    CaptureControlV2Command& cmd_out) noexcept {
    if (buffered_length_ == 0U && byte != kControlMagic[0]) {
        return CaptureControlV2ParseStatus::IgnoredInvalid;
    }

    buffer_[buffered_length_++] = byte;
    if (buffered_length_ < kCaptureControlV2FrameBytes) {
        if (buffered_length_ <= kControlMagic.size() &&
            buffer_[buffered_length_ - 1U] != kControlMagic[buffered_length_ - 1U]) {
            Resynchronize();
            return CaptureControlV2ParseStatus::IgnoredInvalid;
        }
        return CaptureControlV2ParseStatus::Pending;
    }

    CaptureControlV2Command parsed{};
    const bool valid = ValidateAndExtractCommand(buffer_, parsed);
    if (!valid) {
        Resynchronize();
        return CaptureControlV2ParseStatus::IgnoredInvalid;
    }

    buffered_length_ = 0U;
    cmd_out = parsed;
    return CaptureControlV2ParseStatus::CommandReady;
}

void CaptureControlV2Parser::Resynchronize() noexcept {
    for (std::size_t shift = 1U; shift < buffered_length_; ++shift) {
        const std::size_t remaining = buffered_length_ - shift;
        const std::size_t prefix_len = remaining < kControlMagic.size() ? remaining : kControlMagic.size();
        bool match = true;
        for (std::size_t i = 0U; i < prefix_len; ++i) {
            if (buffer_[shift + i] != kControlMagic[i]) {
                match = false;
                break;
            }
        }
        if (match) {
            for (std::size_t i = 0U; i < remaining; ++i) {
                buffer_[i] = buffer_[shift + i];
            }
            buffered_length_ = remaining;
            return;
        }
    }
    buffered_length_ = 0U;
}

}  // namespace ovl::firmware
