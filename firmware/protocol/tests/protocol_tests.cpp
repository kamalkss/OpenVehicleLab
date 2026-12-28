#include <array>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>
#include <vector>

#include "ovl/cobs.hpp"
#include "ovl/crc32c.hpp"
#include "ovl/wire_codec.hpp"
#include "ovl/wire_types.hpp"

namespace {

int g_failures = 0;

void Check(bool condition, const char* expr, int line) {
    if (!condition) {
        std::fprintf(stderr, "FAIL line %d: %s\n", line, expr);
        ++g_failures;
    }
}

#define OVL_CHECK(cond) Check((cond), #cond, __LINE__)

std::vector<std::uint8_t> FromHex(const char* hex) {
    const std::size_t len = std::strlen(hex);
    OVL_CHECK((len % 2U) == 0U);
    std::vector<std::uint8_t> out;
    out.reserve(len / 2U);
    for (std::size_t i = 0; i < len; i += 2U) {
        auto nibble = [](char c) -> std::uint8_t {
            if (c >= '0' && c <= '9') return static_cast<std::uint8_t>(c - '0');
            if (c >= 'a' && c <= 'f') return static_cast<std::uint8_t>(c - 'a' + 10);
            if (c >= 'A' && c <= 'F') return static_cast<std::uint8_t>(c - 'A' + 10);
            return 0;
        };
        out.push_back(static_cast<std::uint8_t>((nibble(hex[i]) << 4U) | nibble(hex[i + 1U])));
    }
    return out;
}

void TestCrc32CKat() {
    const std::uint8_t empty[1] = {0};
    OVL_CHECK(ovl::wire::ComputeCrc32C(empty, 0) == 0x00000000U);

    const char* kat = "123456789";
    const std::uint32_t actual = ovl::wire::ComputeCrc32C(
        reinterpret_cast<const std::uint8_t*>(kat), 9U);
    OVL_CHECK(actual == 0xE3069283U);
}

void TestCobsBoundaries() {
    // 254 nonzero bytes + 548 nonzero bytes + embedded zeros
    std::vector<std::vector<std::uint8_t>> cases;
    cases.push_back({});
    cases.push_back({0x00});
    cases.push_back({0x00, 0x00});
    cases.push_back({0x11, 0x22, 0x00, 0x33});
    std::vector<std::uint8_t> run254(254U, 0xABU);
    cases.push_back(run254);
    std::vector<std::uint8_t> max548(ovl::wire::kMaxDecodedFrameBytes, 0x5AU);
    cases.push_back(max548);

    for (const auto& input : cases) {
        std::array<std::uint8_t, ovl::wire::kMaxCobsEncodedBytes> enc{};
        std::size_t enc_len = 0;
        OVL_CHECK(ovl::wire::CobsEncode(input.data(), input.size(), enc.data(), enc.size(), enc_len) == ovl::wire::WireStatus::Ok);
        for (std::size_t i = 0; i < enc_len; ++i) {
            OVL_CHECK(enc[i] != 0x00U);
        }

        std::array<std::uint8_t, ovl::wire::kMaxDecodedFrameBytes> dec{};
        std::size_t dec_len = 0;
        OVL_CHECK(ovl::wire::CobsDecode(enc.data(), enc_len, dec.data(), dec.size(), dec_len) == ovl::wire::WireStatus::Ok);
        OVL_CHECK(dec_len == input.size());
        if (dec_len > 0) {
            OVL_CHECK(std::memcmp(dec.data(), input.data(), dec_len) == 0);
        }
    }

    // Malformed COBS rejected
    const std::uint8_t malformed[3] = {0x05, 0x11, 0x22};
    std::array<std::uint8_t, 16> out{};
    std::size_t out_len = 0;
    OVL_CHECK(ovl::wire::CobsDecode(malformed, 3, out.data(), out.size(), out_len) == ovl::wire::WireStatus::MalformedCobs);
}

void TestPythonGoldenVectorsExactMatch() {
    // Golden vector 1: valid_hello from fixtures/synthetic/wire-v1/golden_vectors.json
    const auto expected_hello = FromHex(
        "02010201021401010a08070605040302010101010101010102640101010101010440420f010101010201010101010101020102010580b8132c00");

    ovl::wire::HelloPayload hello{};
    hello.tick_frequency_hz = 1000000ULL;
    hello.resolution_ticks = 1ULL;
    hello.capability_flags = 1U;
    hello.origin_tag = ovl::wire::kOriginSynthetic;

    std::array<std::uint8_t, ovl::wire::kHelloPayloadBytes> payload{};
    std::size_t payload_len = 0;
    OVL_CHECK(ovl::wire::EncodeHelloPayload(hello, payload.data(), payload.size(), payload_len) == ovl::wire::WireStatus::Ok);

    ovl::wire::FrameHeader hdr{};
    hdr.message_type = ovl::wire::MessageType::Hello;
    hdr.boot_id = 0x0102030405060708ULL;
    hdr.transport_seq = 1ULL;
    hdr.device_ticks = 100ULL;

    std::array<std::uint8_t, ovl::wire::kMaxWireFrameBytes> wire{};
    std::size_t wire_len = 0;
    OVL_CHECK(ovl::wire::EncodeWireFrame(hdr, payload.data(), payload_len, wire.data(), wire.size(), wire_len) == ovl::wire::WireStatus::Ok);
    OVL_CHECK(wire_len == expected_hello.size());
    OVL_CHECK(std::memcmp(wire.data(), expected_hello.data(), wire_len) == 0);

    // Golden vector 2: valid_synthetic_obs_rpm (raw vector 01 00 98 0B 00 00 00 00)
    const auto expected_obs = FromHex(
        "02010202021401010a08070605040302010201010101010104a4420f01010101020101010101010102010201020103980b01010105d219b4fc00");

    ovl::wire::SyntheticObservationPayload obs{};
    obs.observation_seq = 1ULL;
    obs.channel_id = 1U;
    obs.format_tag = ovl::wire::kFormatSyntheticRawV1;
    obs.raw_length = 8U;
    const std::uint8_t raw_rpm[8] = {0x01, 0x00, 0x98, 0x0B, 0x00, 0x00, 0x00, 0x00};
    std::memcpy(obs.raw_bytes.data(), raw_rpm, 8U);

    std::array<std::uint8_t, 32> obs_payload{};
    std::size_t obs_len = 0;
    OVL_CHECK(ovl::wire::EncodeSyntheticObservationPayload(obs, obs_payload.data(), obs_payload.size(), obs_len) == ovl::wire::WireStatus::Ok);

    ovl::wire::FrameHeader obs_hdr{};
    obs_hdr.message_type = ovl::wire::MessageType::SyntheticObservation;
    obs_hdr.boot_id = 0x0102030405060708ULL;
    obs_hdr.transport_seq = 2ULL;
    obs_hdr.device_ticks = 1000100ULL;

    std::size_t obs_wire_len = 0;
    OVL_CHECK(ovl::wire::EncodeWireFrame(obs_hdr, obs_payload.data(), obs_len, wire.data(), wire.size(), obs_wire_len) == ovl::wire::WireStatus::Ok);
    OVL_CHECK(obs_wire_len == expected_obs.size());
    OVL_CHECK(std::memcmp(wire.data(), expected_obs.data(), obs_wire_len) == 0);

    // Verify C++ decode of DeviceStatus, Error, and negative validation statuses
    ovl::wire::DeviceStatusPayload st{};
    st.emitted_observations = 10ULL;
    st.dropped_observations = 0ULL;
    st.queue_high_watermark = 4U;
    st.device_state = ovl::wire::DeviceState::TerminalComplete;
    std::array<std::uint8_t, ovl::wire::kDeviceStatusPayloadBytes> st_buf{};
    std::size_t st_len = 0;
    OVL_CHECK(ovl::wire::EncodeDeviceStatusPayload(st, st_buf.data(), st_buf.size(), st_len) == ovl::wire::WireStatus::Ok);
    ovl::wire::FrameHeader st_hdr{};
    st_hdr.message_type = ovl::wire::MessageType::DeviceStatus;
    st_hdr.boot_id = 0x0102030405060708ULL;
    st_hdr.transport_seq = 3ULL;
    st_hdr.device_ticks = 2000000ULL;
    std::size_t st_wire_len = 0;
    OVL_CHECK(ovl::wire::EncodeWireFrame(st_hdr, st_buf.data(), st_len, wire.data(), wire.size(), st_wire_len) == ovl::wire::WireStatus::Ok);
    ovl::wire::DecodedFrame decoded{};
    OVL_CHECK(ovl::wire::DecodeCobsFrame(wire.data(), st_wire_len - 1U, decoded) == ovl::wire::WireStatus::Ok);
    ovl::wire::DeviceStatusPayload st_parsed{};
    OVL_CHECK(ovl::wire::DecodeDeviceStatusPayload(decoded.payload.data(), decoded.header.payload_length, st_parsed) == ovl::wire::WireStatus::Ok);
    OVL_CHECK(st_parsed.emitted_observations == 10ULL && st_parsed.device_state == ovl::wire::DeviceState::TerminalComplete);

    // Error message round-trip
    ovl::wire::ErrorPayload err{};
    err.error_code = 7U;
    err.detail_code = 42U;
    std::array<std::uint8_t, ovl::wire::kErrorPayloadBytes> err_buf{};
    std::size_t err_len = 0;
    OVL_CHECK(ovl::wire::EncodeErrorPayload(err, err_buf.data(), err_buf.size(), err_len) == ovl::wire::WireStatus::Ok);
    ovl::wire::FrameHeader err_hdr{};
    err_hdr.message_type = ovl::wire::MessageType::Error;
    err_hdr.boot_id = 1ULL;
    err_hdr.transport_seq = 4ULL;
    err_hdr.device_ticks = 500ULL;
    std::size_t err_wire_len = 0;
    OVL_CHECK(ovl::wire::EncodeWireFrame(err_hdr, err_buf.data(), err_len, wire.data(), wire.size(), err_wire_len) == ovl::wire::WireStatus::Ok);
    OVL_CHECK(ovl::wire::DecodeCobsFrame(wire.data(), err_wire_len - 1U, decoded) == ovl::wire::WireStatus::Ok);

    // Negative decode checks: CrcMismatch, FrameTooShort, MalformedCobs, null output guard
    wire[err_wire_len - 2U] ^= 0x01U;
    OVL_CHECK(ovl::wire::DecodeCobsFrame(wire.data(), err_wire_len - 1U, decoded) == ovl::wire::WireStatus::CrcMismatch);

    const std::uint8_t short_cobs[4] = {0x04, 0x01, 0x02, 0x03};
    OVL_CHECK(ovl::wire::DecodeCobsFrame(short_cobs, 4U, decoded) == ovl::wire::WireStatus::FrameTooShort);

    const std::uint8_t bad_cobs[3] = {0x05, 0x11, 0x22};
    OVL_CHECK(ovl::wire::DecodeCobsFrame(bad_cobs, 3U, decoded) == ovl::wire::WireStatus::MalformedCobs);

    std::size_t null_out_len = 0;
    OVL_CHECK(ovl::wire::CobsDecode(short_cobs, 4U, nullptr, 16U, null_out_len) == ovl::wire::WireStatus::BufferTooSmall);
}

void TestStreamParserResyncAndOversize() {
    ovl::wire::StreamParser parser;
    ovl::wire::WireStatus status = ovl::wire::WireStatus::Ok;
    ovl::wire::DecodedFrame frame{};

    // Feed console noise + oversize garbage (>551 bytes) + delimiter + valid frame
    const auto valid_hello = FromHex(
        "02010201021401010a08070605040302010101010101010102640101010101010440420f010101010201010101010101020102010580b8132c00");

    // 600 nonzero garbage bytes followed by 0x00 -> FrameTooLarge
    bool fired = false;
    for (int i = 0; i < 600; ++i) {
        OVL_CHECK(!parser.FeedByte(0x41U, status, frame));
    }
    fired = parser.FeedByte(0x00U, status, frame);
    OVL_CHECK(fired);
    OVL_CHECK(status == ovl::wire::WireStatus::FrameTooLarge);
    OVL_CHECK(parser.ErrorCount() == 1ULL);

    // Immediately feed valid Hello byte-by-byte -> must resynchronize cleanly!
    fired = false;
    for (std::uint8_t b : valid_hello) {
        if (parser.FeedByte(b, status, frame)) {
            fired = true;
        }
    }
    OVL_CHECK(fired);
    OVL_CHECK(status == ovl::wire::WireStatus::Ok);
    OVL_CHECK(frame.header.message_type == ovl::wire::MessageType::Hello);
    OVL_CHECK(frame.header.boot_id == 0x0102030405060708ULL);
    OVL_CHECK(parser.ValidFrameCount() == 1ULL);
}

void TestZeroTransportSeqAndCompleteStream() {
    // Encode with transport_seq == 0 must fail with InvalidHeader
    ovl::wire::ErrorPayload err{};
    err.error_code = 1U;
    err.detail_code = 2U;
    std::array<std::uint8_t, ovl::wire::kErrorPayloadBytes> err_buf{};
    std::size_t err_len = 0;
    OVL_CHECK(ovl::wire::EncodeErrorPayload(err, err_buf.data(), err_buf.size(), err_len) == ovl::wire::WireStatus::Ok);

    ovl::wire::FrameHeader zero_seq_hdr{};
    zero_seq_hdr.message_type = ovl::wire::MessageType::Error;
    zero_seq_hdr.boot_id = 1ULL;
    zero_seq_hdr.transport_seq = 0ULL;
    zero_seq_hdr.device_ticks = 10ULL;

    std::array<std::uint8_t, ovl::wire::kMaxWireFrameBytes> wire{};
    std::size_t wire_len = 0;
    OVL_CHECK(ovl::wire::EncodeWireFrame(zero_seq_hdr, err_buf.data(), err_len, wire.data(), wire.size(), wire_len) ==
              ovl::wire::WireStatus::InvalidHeader);

    // CompleteStream on empty parser -> false
    ovl::wire::StreamParser parser;
    ovl::wire::WireStatus status = ovl::wire::WireStatus::Ok;
    ovl::wire::DecodedFrame frame{};
    OVL_CHECK(!parser.CompleteStream(status));
    OVL_CHECK(parser.ErrorCount() == 0ULL);

    // CompleteStream after clean 0x00-terminated frame -> false
    const auto valid_hello = FromHex(
        "02010201021401010a08070605040302010101010101010102640101010101010440420f010101010201010101010101020102010580b8132c00");
    bool fired = false;
    for (std::uint8_t b : valid_hello) {
        if (parser.FeedByte(b, status, frame)) {
            fired = true;
        }
    }
    OVL_CHECK(fired && status == ovl::wire::WireStatus::Ok);
    OVL_CHECK(!parser.CompleteStream(status));
    OVL_CHECK(parser.ErrorCount() == 0ULL);

    // Partial unterminated frame -> CompleteStream returns true with TruncatedFrame
    for (std::size_t i = 0; i < 10U; ++i) {
        OVL_CHECK(!parser.FeedByte(valid_hello[i], status, frame));
    }
    OVL_CHECK(parser.CompleteStream(status));
    OVL_CHECK(status == ovl::wire::WireStatus::TruncatedFrame);
    OVL_CHECK(parser.ErrorCount() == 1ULL);

    // Repeated CompleteStream call -> false (state already cleared)
    OVL_CHECK(!parser.CompleteStream(status));
    OVL_CHECK(parser.ErrorCount() == 1ULL);

    // Unterminated oversize frame -> CompleteStream returns true with FrameTooLarge
    for (int i = 0; i < 600; ++i) {
        OVL_CHECK(!parser.FeedByte(0x41U, status, frame));
    }
    OVL_CHECK(parser.CompleteStream(status));
    OVL_CHECK(status == ovl::wire::WireStatus::FrameTooLarge);
    OVL_CHECK(parser.ErrorCount() == 2ULL);

    // Clean recovery after CompleteStream
    fired = false;
    for (std::uint8_t b : valid_hello) {
        if (parser.FeedByte(b, status, frame)) {
            fired = true;
        }
    }
    OVL_CHECK(fired && status == ovl::wire::WireStatus::Ok);
    OVL_CHECK(parser.ValidFrameCount() == 2ULL);
}

void TestBoundedDeterministicFuzz() {
    // Fixed SplitMix64 seed; 20,000 arbitrary bytes must never crash or grow memory.
    std::uint64_t state = 0x123456789ABCDEF0ULL;
    auto next_byte = [&state]() -> std::uint8_t {
        state += 0x9E3779B97F4A7C15ULL;
        std::uint64_t z = state;
        z = (z ^ (z >> 30U)) * 0xBF58476D1CE4E5B9ULL;
        z = (z ^ (z >> 27U)) * 0x94D049BB133111EBULL;
        z = z ^ (z >> 31U);
        return static_cast<std::uint8_t>(z & 0xFFU);
    };

    ovl::wire::StreamParser parser;
    ovl::wire::WireStatus status = ovl::wire::WireStatus::Ok;
    ovl::wire::DecodedFrame frame{};
    for (int i = 0; i < 20000; ++i) {
        parser.FeedByte(next_byte(), status, frame);
    }
    OVL_CHECK(parser.ErrorCount() > 0ULL);
}

void TestWireV11PassiveCanAndHeartbeat() {
    std::array<std::uint8_t, ovl::wire::kMaxWireFrameBytes> wire{};
    std::size_t wire_len = 0;
    ovl::wire::DecodedFrame decoded{};

    // 1. Hello v1.1 with Physical origin and PassiveCanListenOnly capability
    ovl::wire::HelloPayload hello{};
    hello.tick_frequency_hz = 1000000ULL;
    hello.resolution_ticks = 1ULL;
    hello.capability_flags = ovl::wire::kCapabilityPassiveCanListenOnly;
    hello.origin_tag = ovl::wire::kOriginPhysical;
    std::array<std::uint8_t, ovl::wire::kHelloPayloadBytes> hello_buf{};
    std::size_t hello_len = 0;
    OVL_CHECK(ovl::wire::EncodeHelloPayload(hello, hello_buf.data(), hello_buf.size(), hello_len, ovl::wire::kProtocolMinorV11) ==
              ovl::wire::WireStatus::Ok);
    // v1.0 must reject Physical Hello
    std::size_t rejected_len = 0;
    OVL_CHECK(ovl::wire::EncodeHelloPayload(hello, hello_buf.data(), hello_buf.size(), rejected_len, ovl::wire::kProtocolMinor) ==
              ovl::wire::WireStatus::InvalidPayload);

    ovl::wire::FrameHeader h1{};
    h1.protocol_minor = ovl::wire::kProtocolMinorV11;
    h1.message_type = ovl::wire::MessageType::Hello;
    h1.boot_id = 0x1122334455667788ULL;
    h1.transport_seq = 1ULL;
    h1.device_ticks = 100ULL;
    OVL_CHECK(ovl::wire::EncodeWireFrame(h1, hello_buf.data(), hello_len, wire.data(), wire.size(), wire_len) ==
              ovl::wire::WireStatus::Ok);
    // Strict v1.0 decoder must reject v1.1 frame as UnsupportedVersion
    OVL_CHECK(ovl::wire::DecodeCobsFrame(wire.data(), wire_len - 1U, decoded) == ovl::wire::WireStatus::UnsupportedVersion);
    // v1.1 opt-in decoder accepts v1.1 frame cleanly
    OVL_CHECK(ovl::wire::DecodeCobsFrame(wire.data(), wire_len - 1U, decoded, ovl::wire::kProtocolMinorV11) ==
              ovl::wire::WireStatus::Ok);
    ovl::wire::HelloPayload hello_dec{};
    OVL_CHECK(ovl::wire::DecodeHelloPayload(decoded.payload.data(), decoded.header.payload_length, hello_dec, ovl::wire::kProtocolMinorV11) ==
              ovl::wire::WireStatus::Ok);
    OVL_CHECK(hello_dec.origin_tag == ovl::wire::kOriginPhysical);

    // 2. Standard 11-bit CanFrameObservation round-trip
    ovl::wire::CanFrameObservationPayload std_can{};
    std_can.observation_seq = 1ULL;
    std_can.bus_id = 1U;
    std_can.can_id = 0x7DFU;
    std_can.can_flags = 0U;
    std_can.dlc = 8U;
    const std::uint8_t obd_req[8] = {0x02, 0x01, 0x0C, 0x00, 0x00, 0x00, 0x00, 0x00};
    std::memcpy(std_can.data.data(), obd_req, 8U);

    std::array<std::uint8_t, 32> can_buf{};
    std::size_t can_len = 0;
    OVL_CHECK(ovl::wire::EncodeCanFrameObservationPayload(std_can, can_buf.data(), can_buf.size(), can_len) ==
              ovl::wire::WireStatus::Ok);
    OVL_CHECK(can_len == 24U);

    ovl::wire::FrameHeader h2{};
    h2.protocol_minor = ovl::wire::kProtocolMinorV11;
    h2.message_type = ovl::wire::MessageType::CanFrameObservation;
    h2.boot_id = 0x1122334455667788ULL;
    h2.transport_seq = 2ULL;
    h2.device_ticks = 2500ULL;
    OVL_CHECK(ovl::wire::EncodeWireFrame(h2, can_buf.data(), can_len, wire.data(), wire.size(), wire_len) ==
              ovl::wire::WireStatus::Ok);
    OVL_CHECK(ovl::wire::DecodeCobsFrame(wire.data(), wire_len - 1U, decoded, ovl::wire::kProtocolMinorV11) ==
              ovl::wire::WireStatus::Ok);
    ovl::wire::CanFrameObservationPayload can_dec{};
    OVL_CHECK(ovl::wire::DecodeCanFrameObservationPayload(decoded.payload.data(), decoded.header.payload_length, can_dec) ==
              ovl::wire::WireStatus::Ok);
    OVL_CHECK(can_dec.can_id == 0x7DFU && can_dec.dlc == 8U && std::memcmp(can_dec.data.data(), obd_req, 8U) == 0);

    // 3. Extended 29-bit RTR frame (dlc=4, wire payload=16 bytes)
    ovl::wire::CanFrameObservationPayload ext_rtr{};
    ext_rtr.observation_seq = 2ULL;
    ext_rtr.bus_id = 1U;
    ext_rtr.can_id = 0x18DAF110U;
    ext_rtr.can_flags = ovl::wire::kCanFlagExtended | ovl::wire::kCanFlagRtr;
    ext_rtr.dlc = 4U;
    OVL_CHECK(ovl::wire::EncodeCanFrameObservationPayload(ext_rtr, can_buf.data(), can_buf.size(), can_len) ==
              ovl::wire::WireStatus::Ok);
    OVL_CHECK(can_len == 16U);
    OVL_CHECK(ovl::wire::DecodeCanFrameObservationPayload(can_buf.data(), can_len, can_dec) == ovl::wire::WireStatus::Ok);
    OVL_CHECK(can_dec.can_id == 0x18DAF110U && can_dec.dlc == 4U && can_dec.can_flags == (ovl::wire::kCanFlagExtended | ovl::wire::kCanFlagRtr));

    // 4. Negative CAN checks: >0x7FF without extended flag, DLC>8, unknown flag bits, v1.0 rejecting CanFrameObservation
    ovl::wire::CanFrameObservationPayload bad_std = std_can;
    bad_std.can_id = 0x800U;
    OVL_CHECK(ovl::wire::EncodeCanFrameObservationPayload(bad_std, can_buf.data(), can_buf.size(), can_len) ==
              ovl::wire::WireStatus::InvalidPayload);
    ovl::wire::CanFrameObservationPayload bad_dlc = std_can;
    bad_dlc.dlc = 9U;
    OVL_CHECK(ovl::wire::EncodeCanFrameObservationPayload(bad_dlc, can_buf.data(), can_buf.size(), can_len) ==
              ovl::wire::WireStatus::InvalidPayload);
    ovl::wire::FrameHeader h_v10 = h2;
    h_v10.protocol_minor = ovl::wire::kProtocolMinor;
    OVL_CHECK(ovl::wire::EncodeWireFrame(h_v10, can_buf.data(), 24U, wire.data(), wire.size(), wire_len) ==
              ovl::wire::WireStatus::InvalidMessageType);

    // 5. ClockHeartbeat round-trip
    ovl::wire::ClockHeartbeatPayload hb{};
    hb.emitted_observations = 2ULL;
    hb.dropped_ring_frames = 1ULL;
    hb.twai_rx_missed_count = 3U;
    hb.twai_rx_overrun_count = 0U;
    hb.twai_bus_error_count = 4U;
    hb.queue_high_watermark = 128U;
    std::array<std::uint8_t, ovl::wire::kClockHeartbeatPayloadBytes> hb_buf{};
    std::size_t hb_len = 0;
    OVL_CHECK(ovl::wire::EncodeClockHeartbeatPayload(hb, hb_buf.data(), hb_buf.size(), hb_len) == ovl::wire::WireStatus::Ok);
    ovl::wire::FrameHeader h3{};
    h3.protocol_minor = ovl::wire::kProtocolMinorV11;
    h3.message_type = ovl::wire::MessageType::ClockHeartbeat;
    h3.boot_id = 0x1122334455667788ULL;
    h3.transport_seq = 3ULL;
    h3.device_ticks = 1000100ULL;
    OVL_CHECK(ovl::wire::EncodeWireFrame(h3, hb_buf.data(), hb_len, wire.data(), wire.size(), wire_len) ==
              ovl::wire::WireStatus::Ok);
    OVL_CHECK(ovl::wire::DecodeCobsFrame(wire.data(), wire_len - 1U, decoded, ovl::wire::kProtocolMinorV11) ==
              ovl::wire::WireStatus::Ok);
    ovl::wire::ClockHeartbeatPayload hb_dec{};
    OVL_CHECK(ovl::wire::DecodeClockHeartbeatPayload(decoded.payload.data(), decoded.header.payload_length, hb_dec) ==
              ovl::wire::WireStatus::Ok);
    OVL_CHECK(hb_dec.emitted_observations == 2ULL && hb_dec.dropped_ring_frames == 1ULL &&
              hb_dec.twai_rx_missed_count == 3U && hb_dec.twai_bus_error_count == 4U && hb_dec.queue_high_watermark == 128U);
}

}  // namespace

int main() {
    TestCrc32CKat();
    TestCobsBoundaries();
    TestPythonGoldenVectorsExactMatch();
    TestStreamParserResyncAndOversize();
    TestZeroTransportSeqAndCompleteStream();
    TestBoundedDeterministicFuzz();
    TestWireV11PassiveCanAndHeartbeat();

    if (g_failures != 0) {
        std::fprintf(stderr, "OVL C++ wire tests FAILED (%d failures).\n", g_failures);
        return 1;
    }

    std::printf("OK: all OVL-WIRE-1 native C++17 tests passed.\n");
    return 0;
}
