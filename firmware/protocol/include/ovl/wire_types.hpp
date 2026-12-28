#pragma once

#include <array>
#include <cstddef>
#include <cstdint>

namespace ovl::wire {

inline constexpr std::uint8_t kProtocolMajor = 1;
inline constexpr std::uint8_t kProtocolMinor = 0;
inline constexpr std::uint8_t kProtocolMinorV11 = 1;

inline constexpr std::size_t kHeaderBytes = 32;
inline constexpr std::size_t kCrcBytes = 4;
inline constexpr std::size_t kMinDecodedFrameBytes = kHeaderBytes + kCrcBytes;  // 36
inline constexpr std::size_t kMaxPayloadBytes = 512;
inline constexpr std::size_t kMaxDecodedFrameBytes = kHeaderBytes + kMaxPayloadBytes + kCrcBytes;  // 548
inline constexpr std::size_t kMaxCobsEncodedBytes = 551;
inline constexpr std::size_t kMaxWireFrameBytes = 552;

inline constexpr std::uint8_t kFrameDelimiter = 0x00;

inline constexpr std::size_t kHelloPayloadBytes = 20;
inline constexpr std::size_t kSyntheticObsHeaderBytes = 12;
inline constexpr std::size_t kMaxSyntheticObsRawBytes = kMaxPayloadBytes - kSyntheticObsHeaderBytes;  // 500
inline constexpr std::size_t kDeviceStatusPayloadBytes = 28;
inline constexpr std::size_t kErrorPayloadBytes = 8;
inline constexpr std::size_t kCanFrameHeaderBytes = 16;
inline constexpr std::size_t kMaxCanClassicDataBytes = 8;
inline constexpr std::size_t kClockHeartbeatPayloadBytes = 32;

inline constexpr std::uint8_t kOriginSynthetic = 1;
inline constexpr std::uint8_t kOriginPhysical = 2;
inline constexpr std::uint16_t kCapabilitySynthetic = 0x0001U;
inline constexpr std::uint16_t kCapabilityPassiveCanListenOnly = 0x0002U;
inline constexpr std::uint8_t kCanFlagExtended = 0x01U;
inline constexpr std::uint8_t kCanFlagRtr = 0x02U;
inline constexpr std::uint8_t kCanFlagErrorFrame = 0x04U;
inline constexpr std::uint8_t kFormatSyntheticRawV1 = 1;
inline constexpr std::size_t kSyntheticRawV1Bytes = 8;

enum class MessageType : std::uint8_t {
    Hello = 0x01,
    SyntheticObservation = 0x02,
    DeviceStatus = 0x03,
    Error = 0x04,
    CanFrameObservation = 0x05,
    ClockHeartbeat = 0x06,
};

enum class DeviceState : std::uint32_t {
    Running = 1,
    Stopping = 2,
    TerminalComplete = 3,
    Faulted = 4,
};

enum class WireStatus : std::uint8_t {
    Ok = 0,
    BufferTooSmall = 1,
    FrameTooLarge = 2,
    MalformedCobs = 3,
    FrameTooShort = 4,
    LengthMismatch = 5,
    CrcMismatch = 6,
    UnsupportedVersion = 7,
    InvalidHeader = 8,
    InvalidMessageType = 9,
    InvalidPayload = 10,
    TruncatedFrame = 11,
};

struct FrameHeader {
    std::uint8_t protocol_major = kProtocolMajor;
    std::uint8_t protocol_minor = kProtocolMinor;
    MessageType message_type = MessageType::Hello;
    std::uint8_t flags = 0;
    std::uint16_t payload_length = 0;
    std::uint16_t reserved = 0;
    std::uint64_t boot_id = 0;
    std::uint64_t transport_seq = 0;
    std::uint64_t device_ticks = 0;
};

struct HelloPayload {
    std::uint64_t tick_frequency_hz = 0;
    std::uint64_t resolution_ticks = 0;
    std::uint16_t capability_flags = 0;
    std::uint8_t origin_tag = kOriginSynthetic;
    std::uint8_t reserved = 0;
};

struct SyntheticObservationPayload {
    std::uint64_t observation_seq = 0;
    std::uint16_t channel_id = 0;
    std::uint8_t format_tag = kFormatSyntheticRawV1;
    std::uint8_t obs_flags = 0;
    std::size_t raw_length = 0;
    std::array<std::uint8_t, kSyntheticRawV1Bytes> raw_bytes{};
};

struct DeviceStatusPayload {
    std::uint64_t emitted_observations = 0;
    std::uint64_t dropped_observations = 0;
    std::uint32_t queue_high_watermark = 0;
    DeviceState device_state = DeviceState::Running;
    std::uint32_t reserved = 0;
};

struct ErrorPayload {
    std::uint16_t error_code = 0;
    std::uint16_t detail_code = 0;
    std::uint32_t reserved = 0;
};

struct CanFrameObservationPayload {
    std::uint64_t observation_seq = 0;
    std::uint16_t bus_id = 0;
    std::uint32_t can_id = 0;
    std::uint8_t can_flags = 0;
    std::uint8_t dlc = 0;
    std::array<std::uint8_t, kMaxCanClassicDataBytes> data{};
};

struct ClockHeartbeatPayload {
    std::uint64_t emitted_observations = 0;
    std::uint64_t dropped_ring_frames = 0;
    std::uint32_t twai_rx_missed_count = 0;
    std::uint32_t twai_rx_overrun_count = 0;
    std::uint32_t twai_bus_error_count = 0;
    std::uint32_t queue_high_watermark = 0;
};

struct DecodedFrame {
    FrameHeader header{};
    std::array<std::uint8_t, kMaxPayloadBytes> payload{};
};

}  // namespace ovl::wire
