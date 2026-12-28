#pragma once

#include <cstddef>
#include <cstdint>

namespace ovl::wire {

// Portable CRC-32C (Castagnoli, reflected polynomial 0x82F63B78).
// Integrity check only — not cryptographic authentication.
// KAT: crc32c("123456789") == 0xE3069283.
std::uint32_t ComputeCrc32C(const std::uint8_t* data, std::size_t length) noexcept;

}  // namespace ovl::wire
