#include <array>
#include <cinttypes>
#include <cstdint>
#include <cstdio>
#include <cstring>

#if defined(_WIN32)
#include <fcntl.h>
#include <io.h>
#endif

#include "ovl/wire_codec.hpp"
#include "ovl/wire_types.hpp"

namespace {

constexpr std::size_t kMaxDecodeInputBytes = 65536U;

const char* StatusToName(ovl::wire::WireStatus status) noexcept {
    switch (status) {
        case ovl::wire::WireStatus::Ok: return "Ok";
        case ovl::wire::WireStatus::BufferTooSmall: return "BufferTooSmall";
        case ovl::wire::WireStatus::FrameTooLarge: return "FrameTooLarge";
        case ovl::wire::WireStatus::MalformedCobs: return "MalformedCobs";
        case ovl::wire::WireStatus::FrameTooShort: return "FrameTooShort";
        case ovl::wire::WireStatus::LengthMismatch: return "LengthMismatch";
        case ovl::wire::WireStatus::CrcMismatch: return "CrcMismatch";
        case ovl::wire::WireStatus::UnsupportedVersion: return "UnsupportedVersion";
        case ovl::wire::WireStatus::InvalidHeader: return "InvalidHeader";
        case ovl::wire::WireStatus::InvalidMessageType: return "InvalidMessageType";
        case ovl::wire::WireStatus::InvalidPayload: return "InvalidPayload";
        case ovl::wire::WireStatus::TruncatedFrame: return "TruncatedFrame";
    }
    return "Unknown";
}

int RunDecodeMode(std::uint8_t max_minor) {
#if defined(_WIN32)
    _setmode(_fileno(stdin), _O_BINARY);
#endif
    ovl::wire::StreamParser parser(max_minor);
    ovl::wire::WireStatus status = ovl::wire::WireStatus::Ok;
    ovl::wire::DecodedFrame frame{};

    std::array<std::uint8_t, 512> chunk{};
    std::size_t total_read = 0;

    while (true) {
        const std::size_t n = std::fread(chunk.data(), 1U, chunk.size(), stdin);
        if (n == 0U) {
            if (std::ferror(stdin) != 0) {
                std::fprintf(stderr, "Error reading stdin in --decode mode.\n");
                return 2;
            }
            break;
        }
        total_read += n;
        if (total_read > kMaxDecodeInputBytes) {
            std::fprintf(stderr, "Input exceeded maximum decode limit (%zu bytes).\n", kMaxDecodeInputBytes);
            return 2;
        }

        for (std::size_t i = 0; i < n; ++i) {
            if (parser.FeedByte(chunk[i], status, frame)) {
                if (status == ovl::wire::WireStatus::Ok) {
                    std::printf(
                        "OK %u %" PRIu64 " %" PRIu64 " %" PRIu64 " ",
                        static_cast<unsigned>(static_cast<std::uint8_t>(frame.header.message_type)),
                        frame.header.boot_id,
                        frame.header.transport_seq,
                        frame.header.device_ticks);
                    for (std::size_t p = 0; p < frame.header.payload_length; ++p) {
                        std::printf("%02x", static_cast<unsigned>(frame.payload[p]));
                    }
                    std::printf("\n");
                } else {
                    std::printf("ERR %s\n", StatusToName(status));
                }
            }
        }
    }

    if (parser.CompleteStream(status)) {
        std::printf("ERR %s\n", StatusToName(status));
    }

    std::fflush(stdout);
    return 0;
}

int RunProduceMode() {
#if defined(_WIN32)
    _setmode(_fileno(stdout), _O_BINARY);
#endif

    constexpr std::uint64_t kBootId = 0x0102030405060708ULL;
    std::array<std::uint8_t, ovl::wire::kMaxWireFrameBytes> wire{};
    std::size_t wire_len = 0;

    auto emit = [&](const ovl::wire::FrameHeader& hdr, const std::uint8_t* payload, std::size_t len) -> bool {
        if (ovl::wire::EncodeWireFrame(hdr, payload, len, wire.data(), wire.size(), wire_len) != ovl::wire::WireStatus::Ok) {
            return false;
        }
        return std::fwrite(wire.data(), 1U, wire_len, stdout) == wire_len;
    };

    // 1. Hello
    ovl::wire::HelloPayload hello{};
    hello.tick_frequency_hz = 1000000ULL;
    hello.resolution_ticks = 1ULL;
    hello.capability_flags = 1U;
    hello.origin_tag = ovl::wire::kOriginSynthetic;

    std::array<std::uint8_t, ovl::wire::kHelloPayloadBytes> hello_buf{};
    std::size_t hello_len = 0;
    if (ovl::wire::EncodeHelloPayload(hello, hello_buf.data(), hello_buf.size(), hello_len) != ovl::wire::WireStatus::Ok) {
        return 2;
    }

    ovl::wire::FrameHeader h1{};
    h1.message_type = ovl::wire::MessageType::Hello;
    h1.boot_id = kBootId;
    h1.transport_seq = 1ULL;
    h1.device_ticks = 100ULL;
    if (!emit(h1, hello_buf.data(), hello_len)) return 3;

    // 2. SyntheticObservation #1 (engine speed raw=2968)
    ovl::wire::SyntheticObservationPayload obs1{};
    obs1.observation_seq = 1ULL;
    obs1.channel_id = 1U;
    obs1.format_tag = ovl::wire::kFormatSyntheticRawV1;
    obs1.raw_length = 8U;
    const std::uint8_t raw1[8] = {0x01, 0x00, 0x98, 0x0B, 0x00, 0x00, 0x00, 0x00};
    std::memcpy(obs1.raw_bytes.data(), raw1, 8U);

    std::array<std::uint8_t, 32> obs_buf{};
    std::size_t obs_len = 0;
    if (ovl::wire::EncodeSyntheticObservationPayload(obs1, obs_buf.data(), obs_buf.size(), obs_len) != ovl::wire::WireStatus::Ok) {
        return 4;
    }

    ovl::wire::FrameHeader h2{};
    h2.message_type = ovl::wire::MessageType::SyntheticObservation;
    h2.boot_id = kBootId;
    h2.transport_seq = 2ULL;
    h2.device_ticks = 1000100ULL;
    if (!emit(h2, obs_buf.data(), obs_len)) return 5;

    // 3. SyntheticObservation #2 (coolant raw=1250 -> 85.0 degC)
    ovl::wire::SyntheticObservationPayload obs2{};
    obs2.observation_seq = 2ULL;
    obs2.channel_id = 2U;
    obs2.format_tag = ovl::wire::kFormatSyntheticRawV1;
    obs2.raw_length = 8U;
    const std::uint8_t raw2[8] = {0x02, 0x00, 0xE2, 0x04, 0x00, 0x00, 0x00, 0x00};
    std::memcpy(obs2.raw_bytes.data(), raw2, 8U);

    if (ovl::wire::EncodeSyntheticObservationPayload(obs2, obs_buf.data(), obs_buf.size(), obs_len) != ovl::wire::WireStatus::Ok) {
        return 6;
    }

    ovl::wire::FrameHeader h3{};
    h3.message_type = ovl::wire::MessageType::SyntheticObservation;
    h3.boot_id = kBootId;
    h3.transport_seq = 3ULL;
    h3.device_ticks = 2000100ULL;
    if (!emit(h3, obs_buf.data(), obs_len)) return 7;

    // 4. DeviceStatus (TerminalComplete)
    ovl::wire::DeviceStatusPayload st{};
    st.emitted_observations = 2ULL;
    st.dropped_observations = 0ULL;
    st.queue_high_watermark = 2U;
    st.device_state = ovl::wire::DeviceState::TerminalComplete;

    std::array<std::uint8_t, ovl::wire::kDeviceStatusPayloadBytes> st_buf{};
    std::size_t st_len = 0;
    if (ovl::wire::EncodeDeviceStatusPayload(st, st_buf.data(), st_buf.size(), st_len) != ovl::wire::WireStatus::Ok) {
        return 8;
    }

    ovl::wire::FrameHeader h4{};
    h4.message_type = ovl::wire::MessageType::DeviceStatus;
    h4.boot_id = kBootId;
    h4.transport_seq = 4ULL;
    h4.device_ticks = 2000500ULL;
    if (!emit(h4, st_buf.data(), st_len)) return 9;

    std::fflush(stdout);
    return 0;
}

int RunProduceCanMode() {
#if defined(_WIN32)
    _setmode(_fileno(stdout), _O_BINARY);
#endif

    constexpr std::uint64_t kBootId = 0x1122334455667788ULL;
    std::array<std::uint8_t, ovl::wire::kMaxWireFrameBytes> wire{};
    std::size_t wire_len = 0;

    auto emit = [&](const ovl::wire::FrameHeader& hdr, const std::uint8_t* payload, std::size_t len) -> bool {
        if (ovl::wire::EncodeWireFrame(hdr, payload, len, wire.data(), wire.size(), wire_len) != ovl::wire::WireStatus::Ok) {
            return false;
        }
        return std::fwrite(wire.data(), 1U, wire_len, stdout) == wire_len;
    };

    // 1. Hello (v1.1, Physical, PassiveCanListenOnly)
    ovl::wire::HelloPayload hello{};
    hello.tick_frequency_hz = 1000000ULL;
    hello.resolution_ticks = 1ULL;
    hello.capability_flags = ovl::wire::kCapabilityPassiveCanListenOnly;
    hello.origin_tag = ovl::wire::kOriginPhysical;

    std::array<std::uint8_t, ovl::wire::kHelloPayloadBytes> hello_buf{};
    std::size_t hello_len = 0;
    if (ovl::wire::EncodeHelloPayload(hello, hello_buf.data(), hello_buf.size(), hello_len, ovl::wire::kProtocolMinorV11) !=
        ovl::wire::WireStatus::Ok) {
        return 2;
    }

    ovl::wire::FrameHeader h1{};
    h1.protocol_minor = ovl::wire::kProtocolMinorV11;
    h1.message_type = ovl::wire::MessageType::Hello;
    h1.boot_id = kBootId;
    h1.transport_seq = 1ULL;
    h1.device_ticks = 100ULL;
    if (!emit(h1, hello_buf.data(), hello_len)) return 3;

    // 2. CanFrameObservation #1 (11-bit standard CAN frame 0x7DF)
    ovl::wire::CanFrameObservationPayload can1{};
    can1.observation_seq = 1ULL;
    can1.bus_id = 1U;
    can1.can_id = 0x7DFU;
    can1.can_flags = 0U;
    can1.dlc = 8U;
    const std::uint8_t raw1[8] = {0x02, 0x01, 0x0C, 0x00, 0x00, 0x00, 0x00, 0x00};
    std::memcpy(can1.data.data(), raw1, 8U);

    std::array<std::uint8_t, 32> can_buf{};
    std::size_t can_len = 0;
    if (ovl::wire::EncodeCanFrameObservationPayload(can1, can_buf.data(), can_buf.size(), can_len) != ovl::wire::WireStatus::Ok) {
        return 4;
    }

    ovl::wire::FrameHeader h2{};
    h2.protocol_minor = ovl::wire::kProtocolMinorV11;
    h2.message_type = ovl::wire::MessageType::CanFrameObservation;
    h2.boot_id = kBootId;
    h2.transport_seq = 2ULL;
    h2.device_ticks = 2500ULL;
    if (!emit(h2, can_buf.data(), can_len)) return 5;

    // 3. CanFrameObservation #2 (29-bit extended CAN frame 0x18DAF110, dlc=4)
    ovl::wire::CanFrameObservationPayload can2{};
    can2.observation_seq = 2ULL;
    can2.bus_id = 1U;
    can2.can_id = 0x18DAF110U;
    can2.can_flags = ovl::wire::kCanFlagExtended;
    can2.dlc = 4U;
    const std::uint8_t raw2[4] = {0x03, 0x41, 0x0C, 0x1A};
    std::memcpy(can2.data.data(), raw2, 4U);
    if (ovl::wire::EncodeCanFrameObservationPayload(can2, can_buf.data(), can_buf.size(), can_len) != ovl::wire::WireStatus::Ok) {
        return 6;
    }

    ovl::wire::FrameHeader h3{};
    h3.protocol_minor = ovl::wire::kProtocolMinorV11;
    h3.message_type = ovl::wire::MessageType::CanFrameObservation;
    h3.boot_id = kBootId;
    h3.transport_seq = 3ULL;
    h3.device_ticks = 5000ULL;
    if (!emit(h3, can_buf.data(), can_len)) return 7;

    // 4. ClockHeartbeat
    ovl::wire::ClockHeartbeatPayload hb{};
    hb.emitted_observations = 2ULL;
    hb.dropped_ring_frames = 0ULL;
    hb.twai_rx_missed_count = 0U;
    hb.twai_rx_overrun_count = 0U;
    hb.twai_bus_error_count = 0U;
    hb.queue_high_watermark = 2U;

    std::array<std::uint8_t, ovl::wire::kClockHeartbeatPayloadBytes> hb_buf{};
    std::size_t hb_len = 0;
    if (ovl::wire::EncodeClockHeartbeatPayload(hb, hb_buf.data(), hb_buf.size(), hb_len) != ovl::wire::WireStatus::Ok) {
        return 8;
    }

    ovl::wire::FrameHeader h4{};
    h4.protocol_minor = ovl::wire::kProtocolMinorV11;
    h4.message_type = ovl::wire::MessageType::ClockHeartbeat;
    h4.boot_id = kBootId;
    h4.transport_seq = 4ULL;
    h4.device_ticks = 1000100ULL;
    if (!emit(h4, hb_buf.data(), hb_len)) return 9;

    // 5. DeviceStatus (TerminalComplete)
    ovl::wire::DeviceStatusPayload st{};
    st.emitted_observations = 2ULL;
    st.dropped_observations = 0ULL;
    st.queue_high_watermark = 2U;
    st.device_state = ovl::wire::DeviceState::TerminalComplete;

    std::array<std::uint8_t, ovl::wire::kDeviceStatusPayloadBytes> st_buf{};
    std::size_t st_len = 0;
    if (ovl::wire::EncodeDeviceStatusPayload(st, st_buf.data(), st_buf.size(), st_len) != ovl::wire::WireStatus::Ok) {
        return 10;
    }

    ovl::wire::FrameHeader h5{};
    h5.protocol_minor = ovl::wire::kProtocolMinorV11;
    h5.message_type = ovl::wire::MessageType::DeviceStatus;
    h5.boot_id = kBootId;
    h5.transport_seq = 5ULL;
    h5.device_ticks = 1000500ULL;
    if (!emit(h5, st_buf.data(), st_len)) return 11;

    std::fflush(stdout);
    return 0;
}

}  // namespace

int main(int argc, char** argv) {
    if (argc >= 2 && std::strcmp(argv[1], "--decode") == 0) {
        return RunDecodeMode(ovl::wire::kProtocolMinor);
    }
    if (argc >= 2 && std::strcmp(argv[1], "--decode-v11") == 0) {
        return RunDecodeMode(ovl::wire::kProtocolMinorV11);
    }
    if (argc >= 2 && std::strcmp(argv[1], "--produce-can") == 0) {
        return RunProduceCanMode();
    }
    return RunProduceMode();
}
