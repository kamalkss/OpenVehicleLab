#pragma once

#include <array>
#include <cstddef>
#include <cstdint>

#include "ovl/wire_types.hpp"

namespace ovl::wire {

// Payload encoders / decoders (explicit little-endian, zero heap allocation).
WireStatus EncodeHelloPayload(const HelloPayload& hello, std::uint8_t* out, std::size_t cap, std::size_t& len, std::uint8_t protocol_minor = kProtocolMinor) noexcept;
WireStatus DecodeHelloPayload(const std::uint8_t* data, std::size_t len, HelloPayload& out, std::uint8_t protocol_minor = kProtocolMinor) noexcept;

WireStatus EncodeSyntheticObservationPayload(const SyntheticObservationPayload& obs, std::uint8_t* out, std::size_t cap, std::size_t& len) noexcept;
WireStatus DecodeSyntheticObservationPayload(const std::uint8_t* data, std::size_t len, SyntheticObservationPayload& out) noexcept;

WireStatus EncodeDeviceStatusPayload(const DeviceStatusPayload& status, std::uint8_t* out, std::size_t cap, std::size_t& len) noexcept;
WireStatus DecodeDeviceStatusPayload(const std::uint8_t* data, std::size_t len, DeviceStatusPayload& out) noexcept;

WireStatus EncodeErrorPayload(const ErrorPayload& err, std::uint8_t* out, std::size_t cap, std::size_t& len) noexcept;
WireStatus DecodeErrorPayload(const std::uint8_t* data, std::size_t len, ErrorPayload& out) noexcept;

WireStatus EncodeCanFrameObservationPayload(const CanFrameObservationPayload& can, std::uint8_t* out, std::size_t cap, std::size_t& len) noexcept;
WireStatus DecodeCanFrameObservationPayload(const std::uint8_t* data, std::size_t len, CanFrameObservationPayload& out) noexcept;

WireStatus EncodeClockHeartbeatPayload(const ClockHeartbeatPayload& hb, std::uint8_t* out, std::size_t cap, std::size_t& len) noexcept;
WireStatus DecodeClockHeartbeatPayload(const std::uint8_t* data, std::size_t len, ClockHeartbeatPayload& out) noexcept;

// Encodes header + payload + CRC-32C + COBS + trailing 0x00 delimiter into caller-owned wire buffer.
WireStatus EncodeWireFrame(
    const FrameHeader& header,
    const std::uint8_t* payload,
    std::size_t payload_length,
    std::uint8_t* wire_out,
    std::size_t wire_capacity,
    std::size_t& wire_length) noexcept;

// Decodes a single COBS-encoded frame (without trailing 0x00 delimiter) following the strict OVL-WIRE-1 validation order.
WireStatus DecodeCobsFrame(
    const std::uint8_t* cobs_bytes,
    std::size_t cobs_length,
    DecodedFrame& frame_out,
    std::uint8_t max_supported_minor = kProtocolMinor) noexcept;

// Bounded, zero-heap incremental stream parser supporting arbitrary byte fragmentation and resynchronization.
class StreamParser final {
public:
    explicit StreamParser(std::uint8_t max_supported_minor = kProtocolMinor) noexcept
        : max_supported_minor_(max_supported_minor) {}

    void Reset() noexcept;

    // Feeds one byte. Returns true when a 0x00 delimiter completes a frame attempt (valid or error).
    // Empty delimiters (leading/repeated 0x00) return false without incrementing error counters.
    // Single-owner, non-thread-safe, zero heap allocation.
    bool FeedByte(std::uint8_t byte, WireStatus& status_out, DecodedFrame& frame_out) noexcept;

    // Signals end-of-stream. Returns false if the stream ended cleanly at a frame boundary (or if
    // called repeatedly after completion). Returns true with TruncatedFrame (partial buffered frame)
    // or FrameTooLarge (unterminated oversized discard), incrementing ErrorCount and clearing state.
    bool CompleteStream(WireStatus& status_out) noexcept;

    bool HasBufferedPartialFrame() const noexcept { return buffered_length_ > 0 || discarding_oversize_; }
    std::uint64_t ValidFrameCount() const noexcept { return valid_frames_; }
    std::uint64_t ErrorCount() const noexcept { return error_count_; }

private:
    std::array<std::uint8_t, kMaxCobsEncodedBytes> cobs_buffer_{};
    std::size_t buffered_length_ = 0;
    std::uint8_t max_supported_minor_ = kProtocolMinor;
    bool discarding_oversize_ = false;
    std::uint64_t valid_frames_ = 0;
    std::uint64_t error_count_ = 0;
};

}  // namespace ovl::wire
