#include "ovl/crc32c.hpp"

namespace ovl::wire {

namespace {
constexpr std::uint32_t kCrc32CPolyReflected = 0x82F63B78U;
}

std::uint32_t ComputeCrc32C(const std::uint8_t* data, std::size_t length) noexcept {
    std::uint32_t crc = 0xFFFFFFFFU;
    if (data == nullptr || length == 0) {
        return crc ^ 0xFFFFFFFFU;
    }

    for (std::size_t i = 0; i < length; ++i) {
        crc ^= static_cast<std::uint32_t>(data[i]);
        for (int bit = 0; bit < 8; ++bit) {
            if ((crc & 1U) != 0U) {
                crc = (crc >> 1U) ^ kCrc32CPolyReflected;
            } else {
                crc >>= 1U;
            }
        }
    }

    return crc ^ 0xFFFFFFFFU;
}

}  // namespace ovl::wire
