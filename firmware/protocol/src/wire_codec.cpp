#include "ovl/wire_codec.hpp"

#include <cstring>
#include <limits>

#include "ovl/cobs.hpp"
#include "ovl/crc32c.hpp"

namespace ovl::wire {

namespace {

constexpr std::uint64_t kMaxSignedInt64 = static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max());

void WriteU16Le(std::uint8_t* dst, std::uint16_t v) noexcept {
    dst[0] = static_cast<std::uint8_t>(v & 0xFFU);
    dst[1] = static_cast<std::uint8_t>((v >> 8U) & 0xFFU);
}

void WriteU32Le(std::uint8_t* dst, std::uint32_t v) noexcept {
    dst[0] = static_cast<std::uint8_t>(v & 0xFFU);
    dst[1] = static_cast<std::uint8_t>((v >> 8U) & 0xFFU);
    dst[2] = static_cast<std::uint8_t>((v >> 16U) & 0xFFU);
    dst[3] = static_cast<std::uint8_t>((v >> 24U) & 0xFFU);
}

void WriteU64Le(std::uint8_t* dst, std::uint64_t v) noexcept {
    for (std::size_t i = 0; i < 8; ++i) {
        dst[i] = static_cast<std::uint8_t>((v >> (i * 8U)) & 0xFFU);
    }
}

std::uint16_t ReadU16Le(const std::uint8_t* src) noexcept {
    return static_cast<std::uint16_t>(
        static_cast<std::uint16_t>(src[0]) |
        (static_cast<std::uint16_t>(src[1]) << 8U));
}

std::uint32_t ReadU32Le(const std::uint8_t* src) noexcept {
    return static_cast<std::uint32_t>(src[0]) |
           (static_cast<std::uint32_t>(src[1]) << 8U) |
           (static_cast<std::uint32_t>(src[2]) << 16U) |
           (static_cast<std::uint32_t>(src[3]) << 24U);
}

std::uint64_t ReadU64Le(const std::uint8_t* src) noexcept {
    std::uint64_t v = 0;
    for (std::size_t i = 0; i < 8; ++i) {
        v |= (static_cast<std::uint64_t>(src[i]) << (i * 8U));
    }
    return v;
}

bool IsSupportedProtocolMinor(std::uint8_t minor) noexcept {
    return minor == kProtocolMinor || minor == kProtocolMinorV11;
}

bool IsValidMessageType(std::uint8_t minor, std::uint8_t raw) noexcept {
    if (minor == kProtocolMinor) {
        return raw >= static_cast<std::uint8_t>(MessageType::Hello) &&
               raw <= static_cast<std::uint8_t>(MessageType::Error);
    }
    return raw >= static_cast<std::uint8_t>(MessageType::Hello) &&
           raw <= static_cast<std::uint8_t>(MessageType::ClockHeartbeat);
}

bool ValidateHelloFields(const HelloPayload& hello, std::uint8_t minor) noexcept {
    if (hello.tick_frequency_hz == 0 || hello.tick_frequency_hz > kMaxSignedInt64 ||
        hello.resolution_ticks > kMaxSignedInt64 || hello.reserved != 0U) {
        return false;
    }
    if (minor == kProtocolMinor) {
        return (hello.capability_flags & ~kCapabilitySynthetic) == 0U &&
               hello.origin_tag == kOriginSynthetic;
    }
    constexpr std::uint16_t kAllowedCapsV11 = kCapabilitySynthetic | kCapabilityPassiveCanListenOnly;
    return (hello.capability_flags & ~kAllowedCapsV11) == 0U &&
           (hello.origin_tag == kOriginSynthetic || hello.origin_tag == kOriginPhysical);
}

bool ValidateCanFrameFields(const CanFrameObservationPayload& can, std::size_t data_len) noexcept {
    if (can.observation_seq == 0 || can.observation_seq > kMaxSignedInt64 || can.bus_id == 0U) {
        return false;
    }
    constexpr std::uint8_t kAllowedCanFlags = kCanFlagExtended | kCanFlagRtr | kCanFlagErrorFrame;
    if ((can.can_flags & ~kAllowedCanFlags) != 0U) {
        return false;
    }
    const bool is_extended = (can.can_flags & kCanFlagExtended) != 0U;
    const bool is_rtr = (can.can_flags & kCanFlagRtr) != 0U;
    const bool is_err = (can.can_flags & kCanFlagErrorFrame) != 0U;
    if (is_rtr && is_err) {
        return false;
    }
    const std::uint32_t max_id = is_extended ? 0x1FFFFFFFU : 0x7FFU;
    if (can.can_id > max_id || can.dlc > kMaxCanClassicDataBytes) {
        return false;
    }
    const std::size_t expected_data_len = is_rtr ? 0U : static_cast<std::size_t>(can.dlc);
    return data_len == expected_data_len;
}

WireStatus ValidateMessageSpecificPayload(
    std::uint8_t minor,
    MessageType type,
    const std::uint8_t* data,
    std::size_t len) noexcept {
    switch (type) {
        case MessageType::Hello: {
            HelloPayload tmp{};
            return DecodeHelloPayload(data, len, tmp, minor);
        }
        case MessageType::SyntheticObservation: {
            SyntheticObservationPayload tmp{};
            return DecodeSyntheticObservationPayload(data, len, tmp);
        }
        case MessageType::DeviceStatus: {
            DeviceStatusPayload tmp{};
            return DecodeDeviceStatusPayload(data, len, tmp);
        }
        case MessageType::Error: {
            ErrorPayload tmp{};
            return DecodeErrorPayload(data, len, tmp);
        }
        case MessageType::CanFrameObservation: {
            CanFrameObservationPayload tmp{};
            return DecodeCanFrameObservationPayload(data, len, tmp);
        }
        case MessageType::ClockHeartbeat: {
            ClockHeartbeatPayload tmp{};
            return DecodeClockHeartbeatPayload(data, len, tmp);
        }
    }
    return WireStatus::InvalidMessageType;
}

}  // namespace

WireStatus EncodeHelloPayload(
    const HelloPayload& hello,
    std::uint8_t* out,
    std::size_t cap,
    std::size_t& len,
    std::uint8_t protocol_minor) noexcept {
    len = 0;
    if (out == nullptr || cap < kHelloPayloadBytes) {
        return WireStatus::BufferTooSmall;
    }
    if (!IsSupportedProtocolMinor(protocol_minor) || !ValidateHelloFields(hello, protocol_minor)) {
        return WireStatus::InvalidPayload;
    }

    WriteU64Le(out + 0, hello.tick_frequency_hz);
    WriteU64Le(out + 8, hello.resolution_ticks);
    WriteU16Le(out + 16, hello.capability_flags);
    out[18] = hello.origin_tag;
    out[19] = hello.reserved;
    len = kHelloPayloadBytes;
    return WireStatus::Ok;
}

WireStatus DecodeHelloPayload(
    const std::uint8_t* data,
    std::size_t len,
    HelloPayload& out,
    std::uint8_t protocol_minor) noexcept {
    if (data == nullptr || len != kHelloPayloadBytes) {
        return WireStatus::InvalidPayload;
    }
    if (!IsSupportedProtocolMinor(protocol_minor)) {
        return WireStatus::UnsupportedVersion;
    }

    HelloPayload parsed{};
    parsed.tick_frequency_hz = ReadU64Le(data + 0);
    parsed.resolution_ticks = ReadU64Le(data + 8);
    parsed.capability_flags = ReadU16Le(data + 16);
    parsed.origin_tag = data[18];
    parsed.reserved = data[19];

    if (!ValidateHelloFields(parsed, protocol_minor)) {
        return WireStatus::InvalidPayload;
    }

    out = parsed;
    return WireStatus::Ok;
}

WireStatus EncodeSyntheticObservationPayload(const SyntheticObservationPayload& obs, std::uint8_t* out, std::size_t cap, std::size_t& len) noexcept {
    len = 0;
    if (obs.observation_seq == 0 || obs.channel_id == 0 || obs.obs_flags != 0U ||
        obs.format_tag != kFormatSyntheticRawV1 || obs.raw_length != kSyntheticRawV1Bytes) {
        return WireStatus::InvalidPayload;
    }

    const std::size_t total = kSyntheticObsHeaderBytes + obs.raw_length;
    if (out == nullptr || cap < total) {
        return WireStatus::BufferTooSmall;
    }

    WriteU64Le(out + 0, obs.observation_seq);
    WriteU16Le(out + 8, obs.channel_id);
    out[10] = obs.format_tag;
    out[11] = obs.obs_flags;
    std::memcpy(out + kSyntheticObsHeaderBytes, obs.raw_bytes.data(), obs.raw_length);
    len = total;
    return WireStatus::Ok;
}

WireStatus DecodeSyntheticObservationPayload(const std::uint8_t* data, std::size_t len, SyntheticObservationPayload& out) noexcept {
    if (data == nullptr || len <= kSyntheticObsHeaderBytes || len > kMaxPayloadBytes) {
        return WireStatus::InvalidPayload;
    }

    SyntheticObservationPayload parsed{};
    parsed.observation_seq = ReadU64Le(data + 0);
    parsed.channel_id = ReadU16Le(data + 8);
    parsed.format_tag = data[10];
    parsed.obs_flags = data[11];
    parsed.raw_length = len - kSyntheticObsHeaderBytes;

    if (parsed.observation_seq == 0 || parsed.channel_id == 0 || parsed.obs_flags != 0U ||
        parsed.format_tag != kFormatSyntheticRawV1 || parsed.raw_length != kSyntheticRawV1Bytes) {
        return WireStatus::InvalidPayload;
    }

    std::memcpy(parsed.raw_bytes.data(), data + kSyntheticObsHeaderBytes, parsed.raw_length);
    out = parsed;
    return WireStatus::Ok;
}

WireStatus EncodeDeviceStatusPayload(const DeviceStatusPayload& status, std::uint8_t* out, std::size_t cap, std::size_t& len) noexcept {
    len = 0;
    if (out == nullptr || cap < kDeviceStatusPayloadBytes) {
        return WireStatus::BufferTooSmall;
    }

    const std::uint32_t raw_state = static_cast<std::uint32_t>(status.device_state);
    if (raw_state < 1U || raw_state > 4U || status.reserved != 0U) {
        return WireStatus::InvalidPayload;
    }

    WriteU64Le(out + 0, status.emitted_observations);
    WriteU64Le(out + 8, status.dropped_observations);
    WriteU32Le(out + 16, status.queue_high_watermark);
    WriteU32Le(out + 20, raw_state);
    WriteU32Le(out + 24, status.reserved);
    len = kDeviceStatusPayloadBytes;
    return WireStatus::Ok;
}

WireStatus DecodeDeviceStatusPayload(const std::uint8_t* data, std::size_t len, DeviceStatusPayload& out) noexcept {
    if (data == nullptr || len != kDeviceStatusPayloadBytes) {
        return WireStatus::InvalidPayload;
    }

    const std::uint32_t raw_state = ReadU32Le(data + 20);
    const std::uint32_t reserved = ReadU32Le(data + 24);
    if (raw_state < 1U || raw_state > 4U || reserved != 0U) {
        return WireStatus::InvalidPayload;
    }

    out.emitted_observations = ReadU64Le(data + 0);
    out.dropped_observations = ReadU64Le(data + 8);
    out.queue_high_watermark = ReadU32Le(data + 16);
    out.device_state = static_cast<DeviceState>(raw_state);
    out.reserved = reserved;
    return WireStatus::Ok;
}

WireStatus EncodeErrorPayload(const ErrorPayload& err, std::uint8_t* out, std::size_t cap, std::size_t& len) noexcept {
    len = 0;
    if (out == nullptr || cap < kErrorPayloadBytes) {
        return WireStatus::BufferTooSmall;
    }
    if (err.error_code == 0U || err.reserved != 0U) {
        return WireStatus::InvalidPayload;
    }

    WriteU16Le(out + 0, err.error_code);
    WriteU16Le(out + 2, err.detail_code);
    WriteU32Le(out + 4, err.reserved);
    len = kErrorPayloadBytes;
    return WireStatus::Ok;
}

WireStatus DecodeErrorPayload(const std::uint8_t* data, std::size_t len, ErrorPayload& out) noexcept {
    if (data == nullptr || len != kErrorPayloadBytes) {
        return WireStatus::InvalidPayload;
    }

    const std::uint16_t error_code = ReadU16Le(data + 0);
    const std::uint16_t detail_code = ReadU16Le(data + 2);
    const std::uint32_t reserved = ReadU32Le(data + 4);
    if (error_code == 0U || reserved != 0U) {
        return WireStatus::InvalidPayload;
    }

    out.error_code = error_code;
    out.detail_code = detail_code;
    out.reserved = reserved;
    return WireStatus::Ok;
}

WireStatus EncodeCanFrameObservationPayload(
    const CanFrameObservationPayload& can,
    std::uint8_t* out,
    std::size_t cap,
    std::size_t& len) noexcept {
    len = 0;
    const bool is_rtr = (can.can_flags & kCanFlagRtr) != 0U;
    const std::size_t data_len = is_rtr ? 0U : static_cast<std::size_t>(can.dlc);
    if (!ValidateCanFrameFields(can, data_len)) {
        return WireStatus::InvalidPayload;
    }

    const std::size_t total = kCanFrameHeaderBytes + data_len;
    if (out == nullptr || cap < total) {
        return WireStatus::BufferTooSmall;
    }

    WriteU64Le(out + 0, can.observation_seq);
    WriteU16Le(out + 8, can.bus_id);
    WriteU32Le(out + 10, can.can_id);
    out[14] = can.can_flags;
    out[15] = can.dlc;
    if (data_len > 0U) {
        std::memcpy(out + kCanFrameHeaderBytes, can.data.data(), data_len);
    }
    len = total;
    return WireStatus::Ok;
}

WireStatus DecodeCanFrameObservationPayload(
    const std::uint8_t* data,
    std::size_t len,
    CanFrameObservationPayload& out) noexcept {
    if (data == nullptr || len < kCanFrameHeaderBytes || len > (kCanFrameHeaderBytes + kMaxCanClassicDataBytes)) {
        return WireStatus::InvalidPayload;
    }

    CanFrameObservationPayload parsed{};
    parsed.observation_seq = ReadU64Le(data + 0);
    parsed.bus_id = ReadU16Le(data + 8);
    parsed.can_id = ReadU32Le(data + 10);
    parsed.can_flags = data[14];
    parsed.dlc = data[15];
    const std::size_t data_len = len - kCanFrameHeaderBytes;

    if (!ValidateCanFrameFields(parsed, data_len)) {
        return WireStatus::InvalidPayload;
    }

    if (data_len > 0U) {
        std::memcpy(parsed.data.data(), data + kCanFrameHeaderBytes, data_len);
    }
    out = parsed;
    return WireStatus::Ok;
}

WireStatus EncodeClockHeartbeatPayload(
    const ClockHeartbeatPayload& hb,
    std::uint8_t* out,
    std::size_t cap,
    std::size_t& len) noexcept {
    len = 0;
    if (out == nullptr || cap < kClockHeartbeatPayloadBytes) {
        return WireStatus::BufferTooSmall;
    }

    WriteU64Le(out + 0, hb.emitted_observations);
    WriteU64Le(out + 8, hb.dropped_ring_frames);
    WriteU32Le(out + 16, hb.twai_rx_missed_count);
    WriteU32Le(out + 20, hb.twai_rx_overrun_count);
    WriteU32Le(out + 24, hb.twai_bus_error_count);
    WriteU32Le(out + 28, hb.queue_high_watermark);
    len = kClockHeartbeatPayloadBytes;
    return WireStatus::Ok;
}

WireStatus DecodeClockHeartbeatPayload(
    const std::uint8_t* data,
    std::size_t len,
    ClockHeartbeatPayload& out) noexcept {
    if (data == nullptr || len != kClockHeartbeatPayloadBytes) {
        return WireStatus::InvalidPayload;
    }

    out.emitted_observations = ReadU64Le(data + 0);
    out.dropped_ring_frames = ReadU64Le(data + 8);
    out.twai_rx_missed_count = ReadU32Le(data + 16);
    out.twai_rx_overrun_count = ReadU32Le(data + 20);
    out.twai_bus_error_count = ReadU32Le(data + 24);
    out.queue_high_watermark = ReadU32Le(data + 28);
    return WireStatus::Ok;
}

WireStatus EncodeWireFrame(
    const FrameHeader& header,
    const std::uint8_t* payload,
    std::size_t payload_length,
    std::uint8_t* wire_out,
    std::size_t wire_capacity,
    std::size_t& wire_length) noexcept {
    wire_length = 0;
    if (payload_length > kMaxPayloadBytes) {
        return WireStatus::FrameTooLarge;
    }
    if (payload_length > 0 && payload == nullptr) {
        return WireStatus::InvalidPayload;
    }
    if (header.protocol_major != kProtocolMajor || !IsSupportedProtocolMinor(header.protocol_minor)) {
        return WireStatus::UnsupportedVersion;
    }
    if (header.flags != 0U || header.reserved != 0U || header.boot_id == 0U || header.transport_seq == 0U) {
        return WireStatus::InvalidHeader;
    }
    if (!IsValidMessageType(header.protocol_minor, static_cast<std::uint8_t>(header.message_type))) {
        return WireStatus::InvalidMessageType;
    }

    const WireStatus payload_check = ValidateMessageSpecificPayload(
        header.protocol_minor,
        header.message_type,
        payload,
        payload_length);
    if (payload_check != WireStatus::Ok) {
        return payload_check;
    }

    std::array<std::uint8_t, kMaxDecodedFrameBytes> decoded{};
    decoded[0] = header.protocol_major;
    decoded[1] = header.protocol_minor;
    decoded[2] = static_cast<std::uint8_t>(header.message_type);
    decoded[3] = header.flags;
    WriteU16Le(decoded.data() + 4, static_cast<std::uint16_t>(payload_length));
    WriteU16Le(decoded.data() + 6, header.reserved);
    WriteU64Le(decoded.data() + 8, header.boot_id);
    WriteU64Le(decoded.data() + 16, header.transport_seq);
    WriteU64Le(decoded.data() + 24, header.device_ticks);

    if (payload_length > 0) {
        std::memcpy(decoded.data() + kHeaderBytes, payload, payload_length);
    }

    const std::size_t body_len = kHeaderBytes + payload_length;
    const std::uint32_t crc = ComputeCrc32C(decoded.data(), body_len);
    WriteU32Le(decoded.data() + body_len, crc);
    const std::size_t decoded_len = body_len + kCrcBytes;

    if (wire_out == nullptr || wire_capacity < 2) {
        return WireStatus::BufferTooSmall;
    }

    std::size_t cobs_len = 0;
    const WireStatus cobs_status = CobsEncode(decoded.data(), decoded_len, wire_out, wire_capacity - 1U, cobs_len);
    if (cobs_status != WireStatus::Ok) {
        return cobs_status;
    }

    wire_out[cobs_len] = kFrameDelimiter;
    wire_length = cobs_len + 1U;
    return WireStatus::Ok;
}

WireStatus DecodeCobsFrame(
    const std::uint8_t* cobs_bytes,
    std::size_t cobs_length,
    DecodedFrame& frame_out,
    std::uint8_t max_supported_minor) noexcept {
    // 1. Enforce encoded frame limit
    if (cobs_length > kMaxCobsEncodedBytes) {
        return WireStatus::FrameTooLarge;
    }

    // 2. Decode COBS into static bounded buffer
    std::array<std::uint8_t, kMaxDecodedFrameBytes> decoded{};
    std::size_t decoded_len = 0;
    const WireStatus cobs_status = CobsDecode(cobs_bytes, cobs_length, decoded.data(), decoded.size(), decoded_len);
    if (cobs_status != WireStatus::Ok) {
        return cobs_status == WireStatus::BufferTooSmall ? WireStatus::FrameTooLarge : WireStatus::MalformedCobs;
    }

    // 3. Minimum decoded length (32B header + 4B CRC)
    if (decoded_len < kMinDecodedFrameBytes) {
        return WireStatus::FrameTooShort;
    }

    // 4. Declared payload length without overflow
    const std::uint16_t payload_len = ReadU16Le(decoded.data() + 4);
    if (payload_len > kMaxPayloadBytes) {
        return WireStatus::FrameTooLarge;
    }
    const std::size_t expected_len = kHeaderBytes + static_cast<std::size_t>(payload_len) + kCrcBytes;
    if (decoded_len != expected_len) {
        return WireStatus::LengthMismatch;
    }

    // 5. Verify CRC-32C over header + payload
    const std::size_t body_len = kHeaderBytes + static_cast<std::size_t>(payload_len);
    const std::uint32_t expected_crc = ComputeCrc32C(decoded.data(), body_len);
    const std::uint32_t actual_crc = ReadU32Le(decoded.data() + body_len);
    if (actual_crc != expected_crc) {
        return WireStatus::CrcMismatch;
    }

    // 6. Validate protocol version
    const std::uint8_t major = decoded[0];
    const std::uint8_t minor = decoded[1];
    if (major != kProtocolMajor || !IsSupportedProtocolMinor(minor) || minor > max_supported_minor) {
        return WireStatus::UnsupportedVersion;
    }

    // 7. Validate header reserved fields & message type
    const std::uint8_t raw_type = decoded[2];
    const std::uint8_t flags = decoded[3];
    const std::uint16_t reserved = ReadU16Le(decoded.data() + 6);
    const std::uint64_t boot_id = ReadU64Le(decoded.data() + 8);
    const std::uint64_t transport_seq = ReadU64Le(decoded.data() + 16);
    if (flags != 0U || reserved != 0U || boot_id == 0U || transport_seq == 0U) {
        return WireStatus::InvalidHeader;
    }
    if (!IsValidMessageType(minor, raw_type)) {
        return WireStatus::InvalidMessageType;
    }

    const MessageType msg_type = static_cast<MessageType>(raw_type);
    const std::uint8_t* payload_ptr = decoded.data() + kHeaderBytes;

    // 8. Validate message-specific payload
    const WireStatus payload_status = ValidateMessageSpecificPayload(minor, msg_type, payload_ptr, payload_len);
    if (payload_status != WireStatus::Ok) {
        return payload_status;
    }

    frame_out.header.protocol_major = major;
    frame_out.header.protocol_minor = minor;
    frame_out.header.message_type = msg_type;
    frame_out.header.flags = flags;
    frame_out.header.payload_length = payload_len;
    frame_out.header.reserved = reserved;
    frame_out.header.boot_id = boot_id;
    frame_out.header.transport_seq = transport_seq;
    frame_out.header.device_ticks = ReadU64Le(decoded.data() + 24);
    if (payload_len > 0) {
        std::memcpy(frame_out.payload.data(), payload_ptr, payload_len);
    }

    return WireStatus::Ok;
}

void StreamParser::Reset() noexcept {
    buffered_length_ = 0;
    discarding_oversize_ = false;
    valid_frames_ = 0;
    error_count_ = 0;
}

bool StreamParser::FeedByte(std::uint8_t byte, WireStatus& status_out, DecodedFrame& frame_out) noexcept {
    if (byte == kFrameDelimiter) {
        if (discarding_oversize_) {
            discarding_oversize_ = false;
            buffered_length_ = 0;
            ++error_count_;
            status_out = WireStatus::FrameTooLarge;
            return true;
        }

        if (buffered_length_ == 0) {
            return false;  // Empty sync delimiter
        }

        const std::size_t frame_len = buffered_length_;
        buffered_length_ = 0;
        status_out = DecodeCobsFrame(cobs_buffer_.data(), frame_len, frame_out, max_supported_minor_);
        if (status_out == WireStatus::Ok) {
            ++valid_frames_;
        } else {
            ++error_count_;
        }
        return true;
    }

    if (discarding_oversize_) {
        return false;
    }

    if (buffered_length_ >= cobs_buffer_.size()) {
        discarding_oversize_ = true;
        buffered_length_ = 0;
        return false;
    }

    cobs_buffer_[buffered_length_++] = byte;
    return false;
}

bool StreamParser::CompleteStream(WireStatus& status_out) noexcept {
    if (discarding_oversize_) {
        discarding_oversize_ = false;
        buffered_length_ = 0;
        ++error_count_;
        status_out = WireStatus::FrameTooLarge;
        return true;
    }

    if (buffered_length_ > 0) {
        buffered_length_ = 0;
        ++error_count_;
        status_out = WireStatus::TruncatedFrame;
        return true;
    }

    status_out = WireStatus::Ok;
    return false;
}

}  // namespace ovl::wire
