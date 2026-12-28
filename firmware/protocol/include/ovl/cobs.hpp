#pragma once

#include <cstddef>
#include <cstdint>

#include "ovl/wire_types.hpp"

namespace ovl::wire {

// Zero-heap COBS encoder. Output contains no 0x00 bytes (caller appends 0x00 delimiter).
// Precondition: input and output buffers must NOT overlap. On failure, output_length is 0
// and destination bytes may be partially modified.
WireStatus CobsEncode(
    const std::uint8_t* input,
    std::size_t input_length,
    std::uint8_t* output,
    std::size_t output_capacity,
    std::size_t& output_length) noexcept;

// Zero-heap COBS decoder. Rejects empty input, embedded 0x00 bytes, and truncated blocks.
// Precondition: input and output buffers must NOT overlap. On failure, output_length is 0
// and destination bytes may be partially modified.
WireStatus CobsDecode(
    const std::uint8_t* input,
    std::size_t input_length,
    std::uint8_t* output,
    std::size_t output_capacity,
    std::size_t& output_length) noexcept;

}  // namespace ovl::wire
