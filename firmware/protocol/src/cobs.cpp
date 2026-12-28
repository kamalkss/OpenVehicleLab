#include "ovl/cobs.hpp"

namespace ovl::wire {

WireStatus CobsEncode(
    const std::uint8_t* input,
    std::size_t input_length,
    std::uint8_t* output,
    std::size_t output_capacity,
    std::size_t& output_length) noexcept {
    output_length = 0;
    if (output == nullptr || output_capacity == 0) {
        return WireStatus::BufferTooSmall;
    }

    if (input == nullptr && input_length > 0) {
        return WireStatus::InvalidPayload;
    }

    std::size_t code_index = 0;
    std::size_t write_index = 1;
    std::uint8_t code = 1;

    for (std::size_t i = 0; i < input_length; ++i) {
        const std::uint8_t byte = input[i];
        if (byte == 0x00U) {
            output[code_index] = code;
            if (write_index >= output_capacity) {
                return WireStatus::BufferTooSmall;
            }
            code_index = write_index++;
            code = 1;
        } else {
            if (write_index >= output_capacity) {
                return WireStatus::BufferTooSmall;
            }
            output[write_index++] = byte;
            ++code;
            if (code == 0xFFU) {
                output[code_index] = code;
                if (write_index >= output_capacity) {
                    return WireStatus::BufferTooSmall;
                }
                code_index = write_index++;
                code = 1;
            }
        }
    }

    output[code_index] = code;
    output_length = write_index;
    return WireStatus::Ok;
}

WireStatus CobsDecode(
    const std::uint8_t* input,
    std::size_t input_length,
    std::uint8_t* output,
    std::size_t output_capacity,
    std::size_t& output_length) noexcept {
    output_length = 0;
    if (input == nullptr || input_length == 0) {
        return WireStatus::MalformedCobs;
    }

    if (output == nullptr) {
        return WireStatus::BufferTooSmall;
    }

    std::size_t read_index = 0;
    std::size_t write_index = 0;

    while (read_index < input_length) {
        const std::uint8_t code = input[read_index++];
        if (code == 0x00U) {
            return WireStatus::MalformedCobs;
        }

        const std::size_t copy_count = static_cast<std::size_t>(code) - 1U;
        if (copy_count > input_length - read_index) {
            return WireStatus::MalformedCobs;
        }

        if (copy_count > output_capacity - write_index) {
            return WireStatus::BufferTooSmall;
        }

        for (std::size_t i = 0; i < copy_count; ++i) {
            const std::uint8_t b = input[read_index++];
            if (b == 0x00U) {
                return WireStatus::MalformedCobs;
            }
            output[write_index++] = b;
        }

        if (code < 0xFFU && read_index < input_length) {
            if (write_index >= output_capacity) {
                return WireStatus::BufferTooSmall;
            }
            output[write_index++] = 0x00U;
        }
    }

    output_length = write_index;
    return WireStatus::Ok;
}

}  // namespace ovl::wire
