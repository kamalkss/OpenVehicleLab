#include <algorithm>
#include <array>
#include <cstdint>
#include <cstdio>
#include <limits>
#include <memory>
#include <thread>
#include <type_traits>
#include <vector>

#include "ovl/crc32c.hpp"
#include "ovl/wire_codec.hpp"
#include "ovl/firmware/capture_control_v2.hpp"
#include "ovl/firmware/capture_trigger.hpp"
#include "ovl/firmware/passive_can_session.hpp"
#include "ovl/firmware/spsc_ring_buffer.hpp"
#include "ovl/firmware/synthetic_capture_session.hpp"

namespace {

using SingleThreadCancelSignature = ovl::firmware::CaptureStatus (
    ovl::firmware::SyntheticCaptureSession::*)(
        ovl::firmware::IMonotonicClock&,
        ovl::firmware::IByteSink&,
        const bool*) noexcept;
static_assert(std::is_same_v<decltype(&ovl::firmware::SyntheticCaptureSession::RunOnce), SingleThreadCancelSignature>);

int g_failures = 0;

void Check(bool cond, const char* expr, int line) {
    if (!cond) {
        std::fprintf(stderr, "FAIL line %d: %s\n", line, expr);
        ++g_failures;
    }
}

#define CAPTURE_CHECK(cond) Check((cond), #cond, __LINE__)

class ScriptedClock final : public ovl::firmware::IMonotonicClock {
public:
    std::uint64_t freq_hz = 1000000ULL;
    std::uint64_t resolution_ticks = 1ULL;
    std::uint64_t next_ticks = 100ULL;
    std::uint64_t step = 1000ULL;
    bool fail_on_read = false;
    int fail_after_calls = -1;
    std::vector<std::uint64_t> scripted_values{};
    int calls = 0;

    std::uint64_t TickFrequencyHz() const noexcept override { return freq_hz; }
    std::uint64_t ResolutionTicks() const noexcept override { return resolution_ticks; }

    bool TryReadTicks(std::uint64_t& ticks_out) noexcept override {
        ++calls;
        if (fail_on_read || (fail_after_calls > 0 && calls >= fail_after_calls)) {
            return false;
        }
        if (!scripted_values.empty()) {
            const std::size_t idx = static_cast<std::size_t>(calls - 1);
            if (idx < scripted_values.size()) {
                ticks_out = scripted_values[idx];
                return true;
            }
        }
        ticks_out = next_ticks;
        next_ticks += step;
        return true;
    }
};

class MemorySink final : public ovl::firmware::IByteSink {
public:
    std::size_t max_chunk = 4096U;
    int stall_after_writes = -1;
    int fail_after_writes = -1;
    int zero_writes_before_progress = 0;
    bool fail_flush = false;
    bool flushed = false;
    int write_calls = 0;
    std::vector<std::uint8_t> bytes{};

    ovl::firmware::SinkWriteResult Write(const std::uint8_t* data, std::size_t length) noexcept override {
        ++write_calls;
        if (fail_after_writes > 0 && write_calls >= fail_after_writes) {
            return {ovl::firmware::SinkWriteStatus::Error, 0U};
        }
        if (stall_after_writes > 0 && write_calls >= stall_after_writes) {
            return {ovl::firmware::SinkWriteStatus::Ok, 0U};
        }
        if (zero_writes_before_progress > 0) {
            --zero_writes_before_progress;
            return {ovl::firmware::SinkWriteStatus::Ok, 0U};
        }
        const std::size_t n = std::min(length, max_chunk);
        bytes.insert(bytes.end(), data, data + n);
        return {ovl::firmware::SinkWriteStatus::Ok, n};
    }

    bool Flush() noexcept override {
        if (fail_flush) {
            return false;
        }
        flushed = true;
        return true;
    }
};

struct DecodedStreamSummary {
    bool hello_ok = false;
    bool terminal_ok = false;
    std::uint64_t terminal_emitted = 0;
    std::uint64_t obs_count = 0;
    std::uint64_t error_count = 0;
    std::uint64_t last_seq = 0;
    std::uint64_t last_ticks = 0;
};

DecodedStreamSummary ParseAndVerifyStream(const std::vector<std::uint8_t>& data) {
    ovl::wire::StreamParser parser;
    ovl::wire::WireStatus status = ovl::wire::WireStatus::Ok;
    ovl::wire::DecodedFrame frame{};
    DecodedStreamSummary summary{};

    for (std::uint8_t b : data) {
        if (parser.FeedByte(b, status, frame)) {
            if (status != ovl::wire::WireStatus::Ok) {
                ++summary.error_count;
                continue;
            }

            CAPTURE_CHECK(frame.header.transport_seq == summary.last_seq + 1ULL);
            summary.last_seq = frame.header.transport_seq;
            CAPTURE_CHECK(frame.header.device_ticks >= summary.last_ticks);
            summary.last_ticks = frame.header.device_ticks;

            if (frame.header.message_type == ovl::wire::MessageType::Hello) {
                ovl::wire::HelloPayload hp{};
                CAPTURE_CHECK(ovl::wire::DecodeHelloPayload(frame.payload.data(), frame.header.payload_length, hp) ==
                              ovl::wire::WireStatus::Ok);
                CAPTURE_CHECK(hp.tick_frequency_hz == 1000000ULL);
                CAPTURE_CHECK(hp.origin_tag == ovl::wire::kOriginSynthetic);
                summary.hello_ok = true;
            } else if (frame.header.message_type == ovl::wire::MessageType::SyntheticObservation) {
                ovl::wire::SyntheticObservationPayload op{};
                CAPTURE_CHECK(ovl::wire::DecodeSyntheticObservationPayload(
                                  frame.payload.data(), frame.header.payload_length, op) == ovl::wire::WireStatus::Ok);
                ++summary.obs_count;
                CAPTURE_CHECK(op.observation_seq == summary.obs_count);
                CAPTURE_CHECK(op.raw_length == ovl::wire::kSyntheticRawV1Bytes);
            } else if (frame.header.message_type == ovl::wire::MessageType::DeviceStatus) {
                ovl::wire::DeviceStatusPayload sp{};
                CAPTURE_CHECK(ovl::wire::DecodeDeviceStatusPayload(frame.payload.data(), frame.header.payload_length, sp) ==
                              ovl::wire::WireStatus::Ok);
                if (sp.device_state == ovl::wire::DeviceState::TerminalComplete) {
                    summary.terminal_ok = true;
                    summary.terminal_emitted = sp.emitted_observations;
                }
            }
        }
    }

    ovl::wire::WireStatus eof_status = ovl::wire::WireStatus::Ok;
    if (parser.CompleteStream(eof_status)) {
        ++summary.error_count;
    }
    summary.error_count += parser.ErrorCount();
    return summary;
}

void TestDeterministicAndBoundaryCaptures() {
    using namespace ovl::firmware;

    // 1. Determinism & repeated RunOnce rejection
    CaptureConfig cfg{};
    cfg.boot_id = 0x0102030405060708ULL;
    cfg.seed = 42ULL;
    cfg.observation_count = 6U;
    cfg.emit_mid_capture_status = true;

    ScriptedClock clk1, clk2;
    MemorySink sink1, sink2;
    SyntheticCaptureSession s1(cfg), s2(cfg);
    CAPTURE_CHECK(s1.RunOnce(clk1, sink1) == CaptureStatus::Ok);
    CAPTURE_CHECK(s2.RunOnce(clk2, sink2) == CaptureStatus::Ok);
    CAPTURE_CHECK(s1.State() == CaptureState::Completed);
    CAPTURE_CHECK(sink1.flushed && sink1.bytes == sink2.bytes);
    CAPTURE_CHECK(s1.Stats().observations_emitted == 6ULL);
    CAPTURE_CHECK(s1.RunOnce(clk1, sink1) == CaptureStatus::AlreadyExecuted);

    const DecodedStreamSummary parsed = ParseAndVerifyStream(sink1.bytes);
    CAPTURE_CHECK(parsed.hello_ok && parsed.terminal_ok);
    CAPTURE_CHECK(parsed.obs_count == 6ULL && parsed.terminal_emitted == 6ULL);
    CAPTURE_CHECK(parsed.error_count == 0ULL);

    // Seed-1 raw payloads are independently specified by fixtures/synthetic/wire-v1/firmware_capture_oracle.py.
    CaptureConfig oracle_cfg{};
    oracle_cfg.boot_id = 0x0102030405060708ULL;
    oracle_cfg.seed = 1ULL;
    oracle_cfg.observation_count = 2U;
    ScriptedClock oracle_clock;
    MemorySink oracle_sink;
    SyntheticCaptureSession oracle_session(oracle_cfg);
    CAPTURE_CHECK(oracle_session.RunOnce(oracle_clock, oracle_sink) == CaptureStatus::Ok);

    const std::array<std::array<std::uint8_t, 8>, 2> expected_raw{{
        {{0x01U, 0x00U, 0x31U, 0x0BU, 0U, 0U, 0U, 0U}},
        {{0x02U, 0x00U, 0xC3U, 0x04U, 0U, 0U, 0U, 0U}},
    }};
    ovl::wire::StreamParser oracle_parser;
    ovl::wire::WireStatus oracle_status = ovl::wire::WireStatus::Ok;
    ovl::wire::DecodedFrame oracle_frame{};
    std::size_t oracle_observation_index = 0;
    for (std::uint8_t byte : oracle_sink.bytes) {
        if (!oracle_parser.FeedByte(byte, oracle_status, oracle_frame)) {
            continue;
        }

        CAPTURE_CHECK(oracle_status == ovl::wire::WireStatus::Ok);
        if (oracle_status != ovl::wire::WireStatus::Ok ||
            oracle_frame.header.message_type != ovl::wire::MessageType::SyntheticObservation) {
            continue;
        }

        ovl::wire::SyntheticObservationPayload observation{};
        CAPTURE_CHECK(ovl::wire::DecodeSyntheticObservationPayload(
                          oracle_frame.payload.data(), oracle_frame.header.payload_length, observation) ==
                      ovl::wire::WireStatus::Ok);
        CAPTURE_CHECK(oracle_observation_index < expected_raw.size());
        if (oracle_observation_index < expected_raw.size()) {
            CAPTURE_CHECK(observation.observation_seq == oracle_observation_index + 1ULL);
            CAPTURE_CHECK(observation.channel_id == oracle_observation_index + 1U);
            CAPTURE_CHECK(observation.raw_bytes == expected_raw[oracle_observation_index]);
        }
        ++oracle_observation_index;
    }
    CAPTURE_CHECK(oracle_observation_index == expected_raw.size());

    // 2. Zero observations valid capture
    CaptureConfig zero_cfg{};
    zero_cfg.boot_id = 99ULL;
    zero_cfg.observation_count = 0U;
    ScriptedClock zero_clk;
    MemorySink zero_sink;
    SyntheticCaptureSession zero_sess(zero_cfg);
    CAPTURE_CHECK(zero_sess.RunOnce(zero_clk, zero_sink) == CaptureStatus::Ok);
    const DecodedStreamSummary zero_parsed = ParseAndVerifyStream(zero_sink.bytes);
    CAPTURE_CHECK(zero_parsed.hello_ok && zero_parsed.terminal_ok && zero_parsed.obs_count == 0ULL);

    // 3. Partial writes (1-byte & 7-byte chunks) with transient zero-progress retries still succeed losslessly
    for (std::size_t chunk_sz : {std::size_t{1U}, std::size_t{7U}}) {
        CaptureConfig partial_cfg{};
        partial_cfg.boot_id = 77ULL;
        partial_cfg.observation_count = 4U;
        partial_cfg.max_zero_progress_retries = 3U;
        ScriptedClock partial_clk;
        MemorySink partial_sink;
        partial_sink.max_chunk = chunk_sz;
        partial_sink.zero_writes_before_progress = 2;
        SyntheticCaptureSession partial_sess(partial_cfg);
        CAPTURE_CHECK(partial_sess.RunOnce(partial_clk, partial_sink) == CaptureStatus::Ok);
        const DecodedStreamSummary partial_parsed = ParseAndVerifyStream(partial_sink.bytes);
        CAPTURE_CHECK(partial_parsed.obs_count == 4ULL && partial_parsed.terminal_ok && partial_parsed.error_count == 0ULL);
    }
}

void TestInvalidConfigsClockFaultsAndOutputFailures() {
    using namespace ovl::firmware;

    // Invalid boot_id == 0
    {
        CaptureConfig cfg{};
        cfg.boot_id = 0ULL;
        ScriptedClock clk;
        MemorySink sink;
        SyntheticCaptureSession sess(cfg);
        CAPTURE_CHECK(sess.RunOnce(clk, sink) == CaptureStatus::InvalidConfig);
        CAPTURE_CHECK(sess.State() == CaptureState::Faulted);
        CAPTURE_CHECK(sink.bytes.empty());
    }

    // Invalid observation_count > max
    {
        CaptureConfig cfg{};
        cfg.boot_id = 1ULL;
        cfg.observation_count = kMaxSyntheticCaptureObservations + 1U;
        ScriptedClock clk;
        MemorySink sink;
        SyntheticCaptureSession sess(cfg);
        CAPTURE_CHECK(sess.RunOnce(clk, sink) == CaptureStatus::InvalidConfig);
        CAPTURE_CHECK(sess.RunOnce(clk, sink) == CaptureStatus::AlreadyExecuted);
    }

    // Clock frequency 0 or > INT64_MAX, resolution > INT64_MAX, or max_zero_progress_retries == 0
    {
        CaptureConfig cfg{};
        cfg.boot_id = 1ULL;
        ScriptedClock clk;
        clk.freq_hz = 0ULL;
        MemorySink sink;
        SyntheticCaptureSession sess(cfg);
        CAPTURE_CHECK(sess.RunOnce(clk, sink) == CaptureStatus::InvalidConfig);
    }
    {
        CaptureConfig cfg{};
        cfg.boot_id = 1ULL;
        ScriptedClock clk;
        clk.freq_hz = kMaxSignedClockTicks + 1ULL;
        MemorySink sink;
        SyntheticCaptureSession sess(cfg);
        CAPTURE_CHECK(sess.RunOnce(clk, sink) == CaptureStatus::InvalidConfig);
    }
    {
        CaptureConfig cfg{};
        cfg.boot_id = 1ULL;
        ScriptedClock clk;
        clk.resolution_ticks = kMaxSignedClockTicks + 1ULL;
        MemorySink sink;
        SyntheticCaptureSession sess(cfg);
        CAPTURE_CHECK(sess.RunOnce(clk, sink) == CaptureStatus::InvalidConfig);
    }
    {
        CaptureConfig cfg{};
        cfg.boot_id = 1ULL;
        cfg.max_zero_progress_retries = 0U;
        ScriptedClock clk;
        MemorySink sink;
        SyntheticCaptureSession sess(cfg);
        CAPTURE_CHECK(sess.RunOnce(clk, sink) == CaptureStatus::InvalidConfig);
    }

    // Clock failure mid-stream -> does NOT emit TerminalComplete!
    {
        CaptureConfig cfg{};
        cfg.boot_id = 1ULL;
        cfg.observation_count = 4U;
        ScriptedClock clk;
        clk.fail_after_calls = 3;
        MemorySink sink;
        SyntheticCaptureSession sess(cfg);
        CAPTURE_CHECK(sess.RunOnce(clk, sink) == CaptureStatus::ClockFailure);
        CAPTURE_CHECK(sess.State() == CaptureState::Faulted);
        const DecodedStreamSummary parsed = ParseAndVerifyStream(sink.bytes);
        CAPTURE_CHECK(!parsed.terminal_ok);
        CAPTURE_CHECK(parsed.obs_count == 1ULL);
    }

    // Clock backward -> ClockBackward, no TerminalComplete
    {
        CaptureConfig cfg{};
        cfg.boot_id = 1ULL;
        cfg.observation_count = 3U;
        ScriptedClock clk;
        clk.scripted_values = {1000ULL, 1500ULL, 1400ULL};
        MemorySink sink;
        SyntheticCaptureSession sess(cfg);
        CAPTURE_CHECK(sess.RunOnce(clk, sink) == CaptureStatus::ClockBackward);
        const DecodedStreamSummary parsed = ParseAndVerifyStream(sink.bytes);
        CAPTURE_CHECK(!parsed.terminal_ok);
    }

    // Clock > INT64_MAX -> ClockOverflow
    {
        CaptureConfig cfg{};
        cfg.boot_id = 1ULL;
        cfg.observation_count = 2U;
        ScriptedClock clk;
        clk.scripted_values = {kMaxSignedClockTicks + 1ULL};
        MemorySink sink;
        SyntheticCaptureSession sess(cfg);
        CAPTURE_CHECK(sess.RunOnce(clk, sink) == CaptureStatus::ClockOverflow);
        CAPTURE_CHECK(sink.bytes.empty());
    }

    // Zero-progress stall -> WriteStalled, no TerminalComplete
    {
        CaptureConfig cfg{};
        cfg.boot_id = 1ULL;
        cfg.observation_count = 4U;
        cfg.max_zero_progress_retries = 2U;
        ScriptedClock clk;
        MemorySink sink;
        sink.stall_after_writes = 3;
        SyntheticCaptureSession sess(cfg);
        CAPTURE_CHECK(sess.RunOnce(clk, sink) == CaptureStatus::WriteStalled);
        CAPTURE_CHECK(sess.State() == CaptureState::Faulted);
        const DecodedStreamSummary parsed = ParseAndVerifyStream(sink.bytes);
        CAPTURE_CHECK(!parsed.terminal_ok);
    }

    // Sink error mid-stream -> WriteFailure, no TerminalComplete
    {
        CaptureConfig cfg{};
        cfg.boot_id = 1ULL;
        cfg.observation_count = 4U;
        ScriptedClock clk;
        MemorySink sink;
        sink.fail_after_writes = 3;
        SyntheticCaptureSession sess(cfg);
        CAPTURE_CHECK(sess.RunOnce(clk, sink) == CaptureStatus::WriteFailure);
        const DecodedStreamSummary parsed = ParseAndVerifyStream(sink.bytes);
        CAPTURE_CHECK(!parsed.terminal_ok);
    }

    // Flush failure is reported after TerminalComplete bytes were accepted by the sink.
    {
        CaptureConfig cfg{};
        cfg.boot_id = 1ULL;
        cfg.observation_count = 1U;
        ScriptedClock clk;
        MemorySink sink;
        sink.fail_flush = true;
        SyntheticCaptureSession sess(cfg);
        CAPTURE_CHECK(sess.RunOnce(clk, sink) == CaptureStatus::WriteFailure);
        CAPTURE_CHECK(sess.State() == CaptureState::Faulted);
        const DecodedStreamSummary parsed = ParseAndVerifyStream(sink.bytes);
        CAPTURE_CHECK(parsed.terminal_ok && parsed.obs_count == 1ULL);
        CAPTURE_CHECK(!sink.flushed);
        CAPTURE_CHECK(sess.Stats().bytes_written == sink.bytes.size());
    }

    // Failure while writing the terminal frame must not claim completed local output.
    {
        CaptureConfig cfg{};
        cfg.boot_id = 1ULL;
        cfg.observation_count = 0U;
        ScriptedClock clk;
        MemorySink sink;
        sink.fail_after_writes = 2;
        SyntheticCaptureSession sess(cfg);
        CAPTURE_CHECK(sess.RunOnce(clk, sink) == CaptureStatus::WriteFailure);
        CAPTURE_CHECK(sess.State() == CaptureState::Faulted);
        const DecodedStreamSummary parsed = ParseAndVerifyStream(sink.bytes);
        CAPTURE_CHECK(parsed.hello_ok && !parsed.terminal_ok);
    }

    // Cooperative cancel (both pre-start and mid-stream after Hello) -> Cancelled, no TerminalComplete
    {
        CaptureConfig cfg{};
        cfg.boot_id = 1ULL;
        cfg.observation_count = 10U;
        ScriptedClock clk;
        MemorySink sink;
        bool cancel = true;
        SyntheticCaptureSession sess(cfg);
        CAPTURE_CHECK(sess.RunOnce(clk, sink, &cancel) == CaptureStatus::Cancelled);
        CAPTURE_CHECK(sess.State() == CaptureState::Faulted);
        CAPTURE_CHECK(sink.bytes.empty());
    }
    {
        class CancellingClock final : public ovl::firmware::IMonotonicClock {
        public:
            bool* cancel_flag = nullptr;
            int reads = 0;
            std::uint64_t TickFrequencyHz() const noexcept override { return 1000000ULL; }
            std::uint64_t ResolutionTicks() const noexcept override { return 1ULL; }
            bool TryReadTicks(std::uint64_t& ticks_out) noexcept override {
                ++reads;
                if (reads == 3 && cancel_flag != nullptr) {
                    *cancel_flag = true;
                }
                ticks_out = static_cast<std::uint64_t>(reads) * 1000ULL;
                return true;
            }
        };
        CaptureConfig cfg{};
        cfg.boot_id = 1ULL;
        cfg.observation_count = 4U;
        bool cancel = false;
        CancellingClock clk;
        clk.cancel_flag = &cancel;
        MemorySink sink;
        SyntheticCaptureSession sess(cfg);
        CAPTURE_CHECK(sess.RunOnce(clk, sink, &cancel) == CaptureStatus::Cancelled);
        CAPTURE_CHECK(sess.State() == CaptureState::Faulted);
        const DecodedStreamSummary parsed = ParseAndVerifyStream(sink.bytes);
        CAPTURE_CHECK(parsed.hello_ok && !parsed.terminal_ok);
    }
}

void TestOneShotTriggerGateValidatesVersionOpcodeAndCrc() {
    std::array<std::uint8_t, ovl::firmware::kCaptureTriggerFrameBytes> command{
        'O', 'V', 'L', 'C', 1U, 1U, 0U, 0U, 0U, 0U};
    const std::uint32_t crc = ovl::wire::ComputeCrc32C(command.data(), 6U);
    command[6] = static_cast<std::uint8_t>(crc & 0xFFU);
    command[7] = static_cast<std::uint8_t>((crc >> 8U) & 0xFFU);
    command[8] = static_cast<std::uint8_t>((crc >> 16U) & 0xFFU);
    command[9] = static_cast<std::uint8_t>((crc >> 24U) & 0xFFU);

    ovl::firmware::CaptureTriggerGate gate;
    CAPTURE_CHECK(!gate.HasTriggered());
    for (std::size_t i = 0; i < command.size() - 1U; ++i) {
        CAPTURE_CHECK(gate.FeedByte(command[i]) == ovl::firmware::CaptureTriggerResult::Pending);
    }
    CAPTURE_CHECK(gate.FeedByte(command.back()) == ovl::firmware::CaptureTriggerResult::StartCapture);
    CAPTURE_CHECK(gate.HasTriggered());

    for (std::uint8_t byte : command) {
        CAPTURE_CHECK(gate.FeedByte(byte) != ovl::firmware::CaptureTriggerResult::StartCapture);
    }

    ovl::firmware::CaptureTriggerGate invalid_gate;
    command[4] = 2U; // Unsupported control protocol version; the CRC is now invalid as well.
    ovl::firmware::CaptureTriggerResult result = ovl::firmware::CaptureTriggerResult::Pending;
    for (std::uint8_t byte : command) {
        result = invalid_gate.FeedByte(byte);
    }
    CAPTURE_CHECK(result == ovl::firmware::CaptureTriggerResult::IgnoredInvalid);
    CAPTURE_CHECK(!invalid_gate.HasTriggered());

    auto bad_crc_command = command;
    bad_crc_command[4] = 1U;
    bad_crc_command[5] = 1U;
    const std::uint32_t valid_crc = ovl::wire::ComputeCrc32C(bad_crc_command.data(), 6U);
    bad_crc_command[6] = static_cast<std::uint8_t>(valid_crc & 0xFFU);
    bad_crc_command[7] = static_cast<std::uint8_t>((valid_crc >> 8U) & 0xFFU);
    bad_crc_command[8] = static_cast<std::uint8_t>((valid_crc >> 16U) & 0xFFU);
    bad_crc_command[9] = static_cast<std::uint8_t>((valid_crc >> 24U) & 0xFFU);
    bad_crc_command[9] ^= 0x01U;
    ovl::firmware::CaptureTriggerGate bad_crc_gate;
    for (std::uint8_t byte : bad_crc_command) {
        result = bad_crc_gate.FeedByte(byte);
    }
    CAPTURE_CHECK(result == ovl::firmware::CaptureTriggerResult::IgnoredInvalid);
    CAPTURE_CHECK(!bad_crc_gate.HasTriggered());

    // An invalid command followed immediately by a valid command whose magic is
    // inside the rejected ten-byte window must resynchronize without data loss.
    std::array<std::uint8_t, 16U> overlapping{};
    overlapping[0] = 'O';
    overlapping[1] = 'V';
    overlapping[2] = 'L';
    overlapping[3] = 'C';
    overlapping[4] = 0U;
    overlapping[5] = 0U;
    // Restore a valid version/opcode/CRC for the request that overlaps the bad frame.
    command[4] = 1U;
    const std::uint32_t restored_crc = ovl::wire::ComputeCrc32C(command.data(), 6U);
    command[6] = static_cast<std::uint8_t>(restored_crc & 0xFFU);
    command[7] = static_cast<std::uint8_t>((restored_crc >> 8U) & 0xFFU);
    command[8] = static_cast<std::uint8_t>((restored_crc >> 16U) & 0xFFU);
    command[9] = static_cast<std::uint8_t>((restored_crc >> 24U) & 0xFFU);
    std::copy(command.begin(), command.begin() + 4, overlapping.begin() + 6);
    std::copy(command.begin() + 4, command.end(), overlapping.begin() + 10);
    ovl::firmware::CaptureTriggerGate resync_gate;
    for (std::size_t i = 0; i < 10U; ++i) {
        result = resync_gate.FeedByte(overlapping[i]);
    }
    CAPTURE_CHECK(result == ovl::firmware::CaptureTriggerResult::IgnoredInvalid);
    for (std::size_t i = 10U; i < overlapping.size(); ++i) {
        result = resync_gate.FeedByte(overlapping[i]);
    }
    CAPTURE_CHECK(result == ovl::firmware::CaptureTriggerResult::StartCapture);
}

std::array<std::uint8_t, ovl::firmware::kCaptureControlV2FrameBytes> BuildControlV2(
    std::uint8_t opcode,
    std::uint8_t arg0,
    std::uint8_t arg1) {
    std::array<std::uint8_t, ovl::firmware::kCaptureControlV2FrameBytes> cmd{
        'O', 'V', 'L', 'C', 0x02U, opcode, arg0, arg1, 0U, 0U, 0U, 0U};
    const std::uint32_t crc = ovl::wire::ComputeCrc32C(cmd.data(), 8U);
    cmd[8] = static_cast<std::uint8_t>(crc & 0xFFU);
    cmd[9] = static_cast<std::uint8_t>((crc >> 8U) & 0xFFU);
    cmd[10] = static_cast<std::uint8_t>((crc >> 16U) & 0xFFU);
    cmd[11] = static_cast<std::uint8_t>((crc >> 24U) & 0xFFU);
    return cmd;
}

void TestSpscRingBufferWrapOverflowAndConcurrentStress() {
    ovl::firmware::SpscRingBuffer<std::uint32_t, 8U> small_ring;
    for (std::uint32_t i = 1U; i <= 8U; ++i) {
        CAPTURE_CHECK(small_ring.TryPush(i));
    }
    CAPTURE_CHECK(small_ring.HighWatermark() == 8U);
    CAPTURE_CHECK(!small_ring.TryPush(9U));
    CAPTURE_CHECK(small_ring.DroppedCount() == 1ULL);

    for (std::uint32_t expected = 1U; expected <= 8U; ++expected) {
        std::uint32_t actual = 0U;
        CAPTURE_CHECK(small_ring.TryPop(actual));
        CAPTURE_CHECK(actual == expected);
    }
    std::uint32_t empty_val = 0U;
    CAPTURE_CHECK(!small_ring.TryPop(empty_val));

    // Concurrent two-thread 50,000-item stress test (verifies FIFO order, exact backpressure drop count, zero corruption)
    constexpr std::uint32_t kTotalItems = 50000U;
    auto big_ring = std::make_unique<ovl::firmware::SpscRingBuffer<ovl::firmware::CapturedCanFrame, 1024U>>();
    std::uint64_t expected_backpressure_drops = 0ULL;
    std::thread producer([&]() {
        for (std::uint32_t i = 1U; i <= kTotalItems; ++i) {
            ovl::firmware::CapturedCanFrame f{};
            f.device_ticks = i;
            f.can_id = (i & 0x7FFU);
            f.dlc = 4U;
            f.data[0] = static_cast<std::uint8_t>(i & 0xFFU);
            while (!big_ring->TryPush(f)) {
                ++expected_backpressure_drops;
                std::this_thread::yield();
            }
        }
    });

    std::uint32_t received = 0U;
    bool order_ok = true;
    while (received < kTotalItems) {
        ovl::firmware::CapturedCanFrame out{};
        if (big_ring->TryPop(out)) {
            ++received;
            if (out.device_ticks != received || out.can_id != (received & 0x7FFU) || out.dlc != 4U ||
                out.data[0] != static_cast<std::uint8_t>(received & 0xFFU)) {
                order_ok = false;
                break;
            }
        } else {
            std::this_thread::yield();
        }
    }
    producer.join();
    CAPTURE_CHECK(order_ok);
    CAPTURE_CHECK(received == kTotalItems);
    CAPTURE_CHECK(big_ring->DroppedCount() == expected_backpressure_drops);
}

void TestCaptureControlV2ParserValidationAndResync() {
    ovl::firmware::CaptureControlV2Parser parser;
    ovl::firmware::CaptureControlV2Command cmd{};

    const auto start_can = BuildControlV2(0x02U, 0x03U, 0x01U);  // 500 kbps, bus 1
    ovl::firmware::CaptureControlV2ParseStatus st = ovl::firmware::CaptureControlV2ParseStatus::Pending;
    for (std::uint8_t b : start_can) {
        st = parser.FeedByte(b, cmd);
    }
    CAPTURE_CHECK(st == ovl::firmware::CaptureControlV2ParseStatus::CommandReady);
    CAPTURE_CHECK(cmd.opcode == ovl::firmware::CaptureControlV2Opcode::StartPassiveCanListenOnly);
    CAPTURE_CHECK(cmd.bitrate_code == ovl::firmware::CanBitrateCode::Kbps500);
    CAPTURE_CHECK(cmd.bus_id == 1U);

    // Invalid bitrate or bus_id=0 or unknown opcode must be rejected
    const auto bad_bitrate = BuildControlV2(0x02U, 0x05U, 0x01U);
    for (std::uint8_t b : bad_bitrate) {
        st = parser.FeedByte(b, cmd);
    }
    CAPTURE_CHECK(st == ovl::firmware::CaptureControlV2ParseStatus::IgnoredInvalid);

    const auto bad_opcode = BuildControlV2(0x99U, 0x00U, 0x00U);
    for (std::uint8_t b : bad_opcode) {
        st = parser.FeedByte(b, cmd);
    }
    CAPTURE_CHECK(st == ovl::firmware::CaptureControlV2ParseStatus::IgnoredInvalid);

    // Overlapping valid StopCapture inside malformed frame must resynchronize cleanly
    const auto stop_cmd = BuildControlV2(0x03U, 0x00U, 0x00U);
    std::array<std::uint8_t, 18U> overlap{'O', 'V', 'L', 'C', 0x02U, 0x00U};
    std::copy(stop_cmd.begin(), stop_cmd.end(), overlap.begin() + 6);
    bool got_stop = false;
    for (std::uint8_t b : overlap) {
        if (parser.FeedByte(b, cmd) == ovl::firmware::CaptureControlV2ParseStatus::CommandReady) {
            got_stop = (cmd.opcode == ovl::firmware::CaptureControlV2Opcode::StopCapture);
        }
    }
    CAPTURE_CHECK(got_stop);
}

void TestPassiveCanSessionBatchingHeartbeatDropTrackingAndStall() {
    auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
    ScriptedClock clock;
    clock.scripted_values = {100ULL, 1000200ULL, 1000500ULL};
    MemorySink sink;
    ovl::firmware::PassiveCanSessionConfig cfg{};
    cfg.boot_id = 0xAABBCCDDEEFF0011ULL;
    cfg.bus_id = 1U;
    cfg.heartbeat_interval_ticks = 1000000ULL;

    CAPTURE_CHECK(session->Start(cfg, clock, sink) == ovl::firmware::CaptureStatus::Ok);

    // Overflow ring by pushing 2050 frames (capacity 2048 -> 2 ring drops)
    for (std::uint32_t i = 0; i < 2050U; ++i) {
        ovl::firmware::CapturedCanFrame f{};
        f.device_ticks = 500ULL + i * 100ULL;
        f.can_id = 0x100U + (i & 0xFU);
        f.dlc = 2U;
        f.data[0] = static_cast<std::uint8_t>(i & 0xFFU);
        f.data[1] = 0x5AU;
        session->PushFrameFromProducer(f);
    }

    ovl::firmware::TwaiErrorCounters counters{};
    counters.rx_missed_count = 3U;
    counters.bus_error_count = 1U;
    CAPTURE_CHECK(session->PumpAvailable(clock, sink, counters, false) == ovl::firmware::CaptureStatus::Ok);
    CAPTURE_CHECK(session->Stop(clock, sink, counters) == ovl::firmware::CaptureStatus::Ok);
    CAPTURE_CHECK(sink.flushed);
    CAPTURE_CHECK(session->Stats().observations_emitted == 2048ULL);
    CAPTURE_CHECK(session->Stats().dropped_ring_frames == 2ULL);
    CAPTURE_CHECK(session->Stats().heartbeats_emitted >= 2ULL);

    // Independently parse emitted stream to verify contiguous seq, non-decreasing ticks, and terminal drop sum
    ovl::wire::StreamParser parser(ovl::wire::kProtocolMinorV11);
    ovl::wire::WireStatus ws = ovl::wire::WireStatus::Ok;
    ovl::wire::DecodedFrame df{};
    std::uint64_t expected_seq = 1ULL;
    std::uint64_t last_ticks = 0ULL;
    std::uint64_t can_count = 0ULL;
    bool saw_terminal = false;
    std::uint64_t terminal_drops = 0ULL;
    for (std::uint8_t b : sink.bytes) {
        if (parser.FeedByte(b, ws, df)) {
            CAPTURE_CHECK(ws == ovl::wire::WireStatus::Ok);
            CAPTURE_CHECK(df.header.protocol_minor == ovl::wire::kProtocolMinorV11);
            CAPTURE_CHECK(df.header.transport_seq == expected_seq++);
            CAPTURE_CHECK(df.header.device_ticks >= last_ticks);
            last_ticks = df.header.device_ticks;
            if (df.header.message_type == ovl::wire::MessageType::CanFrameObservation) {
                ++can_count;
            } else if (df.header.message_type == ovl::wire::MessageType::DeviceStatus) {
                ovl::wire::DeviceStatusPayload sp{};
                CAPTURE_CHECK(ovl::wire::DecodeDeviceStatusPayload(df.payload.data(), df.header.payload_length, sp) ==
                              ovl::wire::WireStatus::Ok);
                saw_terminal = (sp.device_state == ovl::wire::DeviceState::TerminalComplete);
                terminal_drops = sp.dropped_observations;
            }
        }
    }
    CAPTURE_CHECK(can_count == 2048ULL);
    CAPTURE_CHECK(saw_terminal);
    CAPTURE_CHECK(terminal_drops == 5ULL);  // 2 ring drops + 3 twai missed

    // Stall during pump must fault cleanly and emit no TerminalComplete
    session->Reset();
    ScriptedClock stall_clock;
    MemorySink stall_sink;
    CAPTURE_CHECK(session->Start(cfg, stall_clock, stall_sink) == ovl::firmware::CaptureStatus::Ok);
    stall_sink.stall_after_writes = stall_sink.write_calls + 1;
    for (int i = 0; i < 200; ++i) {
        ovl::firmware::CapturedCanFrame f{};
        f.device_ticks = 200ULL + static_cast<std::uint64_t>(i);
        f.can_id = 0x200U;
        f.dlc = 8U;
        session->PushFrameFromProducer(f);
    }
    CAPTURE_CHECK(session->PumpAvailable(stall_clock, stall_sink, {}, true) == ovl::firmware::CaptureStatus::WriteStalled);
    CAPTURE_CHECK(session->State() == ovl::firmware::CaptureState::Faulted);
    CAPTURE_CHECK(session->Stop(stall_clock, stall_sink, {}) == ovl::firmware::CaptureStatus::AlreadyExecuted);
}

class FakePassiveCanDriver final : public ovl::firmware::IPassiveCanDriver {
public:
    bool fail_install = false;
    bool fail_start = false;
    bool fail_worker = false;
    bool fail_quiesce = false;
    bool fail_counter_read = false;
    bool fail_cutoff = false;
    int install_calls = 0;
    int start_calls = 0;
    int worker_calls = 0;
    int stop_calls = 0;
    int quiesce_calls = 0;
    bool driver_installed = false;
    bool driver_started = false;
    bool worker_running = false;
    ovl::firmware::TwaiErrorCounters final_counters{};
    std::uint32_t unread_rx_frames_after_drain = 0U;
    std::uint32_t non_timeout_rx_errors = 0U;
    std::vector<ovl::firmware::CapturedCanFrame> queued_driver_frames{};
    ovl::firmware::PassiveCanCaptureSession* session_to_push = nullptr;
    std::vector<ovl::firmware::CapturedCanFrame> startup_frames{};
    bool saw_starting_phase_in_hook = false;
    ovl::firmware::IMonotonicClock* starting_ping_clock = nullptr;
    ovl::firmware::IByteSink* starting_ping_sink = nullptr;
    ovl::firmware::CaptureStatus starting_ping_status = ovl::firmware::CaptureStatus::Cancelled;
    bool starting_ping_phase_preserved = false;

    bool InstallDriver() noexcept override {
        ++install_calls;
        if (fail_install) {
            return false;
        }
        driver_installed = true;
        return true;
    }

    bool StartDriver() noexcept override {
        ++start_calls;
        if (fail_start) {
            return false;
        }
        driver_started = true;
        return true;
    }

    bool StartRxWorker() noexcept override {
        ++worker_calls;
        if (fail_worker) {
            return false;
        }
        worker_running = true;
        if (session_to_push != nullptr) {
            saw_starting_phase_in_hook =
                (session_to_push->Phase() == ovl::firmware::PassiveSessionPhase::Starting);
            for (const auto& f : startup_frames) {
                (void)session_to_push->PushFrameFromProducer(f);
            }
            if (starting_ping_clock != nullptr && starting_ping_sink != nullptr) {
                starting_ping_status = session_to_push->HandleStatusPing(
                    0ULL, *starting_ping_clock, *starting_ping_sink, {});
                starting_ping_phase_preserved =
                    (session_to_push->Phase() == ovl::firmware::PassiveSessionPhase::Starting);
            }
        }
        return true;
    }

    void StopAndUninstall() noexcept override {
        ++stop_calls;
        worker_running = false;
        driver_started = false;
        driver_installed = false;
    }

    ovl::firmware::TwaiStatusReadResult ReadStatus() noexcept override {
        if (fail_counter_read) {
            return ovl::firmware::TwaiStatusReadResult{false, {}, unread_rx_frames_after_drain, non_timeout_rx_errors};
        }
        return ovl::firmware::TwaiStatusReadResult{
            true, final_counters, unread_rx_frames_after_drain, non_timeout_rx_errors};
    }

    ovl::firmware::TwaiStopResult StopAndQuiesce() noexcept override {
        ++quiesce_calls;
        ovl::firmware::TwaiStopResult res{};
        res.cutoff_ok = !fail_cutoff;
        driver_started = false;

        if (fail_quiesce) {
            res.worker_quiesced = false;
            res.counters_valid = false;
            res.uninstall_ok = false;
            return res;
        }

        worker_running = false;
        res.worker_quiesced = true;

        if (session_to_push != nullptr) {
            for (const auto& f : queued_driver_frames) {
                (void)session_to_push->PushFrameFromProducer(f);
            }
            queued_driver_frames.clear();
        }

        res.counters_valid = !fail_counter_read;
        if (res.counters_valid) {
            res.counters = final_counters;
        }
        res.unread_rx_frames = unread_rx_frames_after_drain;
        res.non_timeout_rx_errors = non_timeout_rx_errors;
        driver_installed = false;
        res.uninstall_ok = true;
        return res;
    }
};

std::vector<ovl::wire::DecodedFrame> ParseV11Stream(const std::vector<std::uint8_t>& bytes) {
    ovl::wire::StreamParser parser(ovl::wire::kProtocolMinorV11);
    std::vector<ovl::wire::DecodedFrame> out;
    ovl::wire::WireStatus ws = ovl::wire::WireStatus::Ok;
    ovl::wire::DecodedFrame df{};
    for (std::uint8_t b : bytes) {
        if (parser.FeedByte(b, ws, df)) {
            CAPTURE_CHECK(ws == ovl::wire::WireStatus::Ok);
            out.push_back(df);
        }
    }
    CAPTURE_CHECK(!parser.CompleteStream(ws));
    return out;
}

void TestPassiveCanStartupFailureInjectionAndNoLeakedWorker() {
    ovl::firmware::PassiveCanSessionConfig cfg{};
    cfg.boot_id = 0x1122334455667788ULL;
    cfg.bus_id = 1U;
    cfg.heartbeat_interval_ticks = 1000000ULL;

    // 1. Driver install failure -> no Hello, latched Faulted, 0 workers, second Start rejected
    {
        auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
        ScriptedClock clock;
        MemorySink sink;
        FakePassiveCanDriver driver;
        driver.fail_install = true;

        CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Cancelled);
        CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Faulted);
        CAPTURE_CHECK(session->State() == ovl::firmware::CaptureState::Faulted);
        CAPTURE_CHECK(session->LastFaultReason() == ovl::firmware::PassiveFaultReason::DriverInstallFailed);
        CAPTURE_CHECK(driver.install_calls == 1);
        CAPTURE_CHECK(driver.start_calls == 0);
        CAPTURE_CHECK(driver.worker_calls == 0);
        CAPTURE_CHECK(!driver.worker_running);

        const auto frames = ParseV11Stream(sink.bytes);
        CAPTURE_CHECK(frames.size() == 1U);
        CAPTURE_CHECK(frames[0].header.message_type == ovl::wire::MessageType::DeviceStatus);
        ovl::wire::DeviceStatusPayload sp{};
        CAPTURE_CHECK(ovl::wire::DecodeDeviceStatusPayload(
                          frames[0].payload.data(), frames[0].header.payload_length, sp) == ovl::wire::WireStatus::Ok);
        CAPTURE_CHECK(sp.device_state == ovl::wire::DeviceState::Faulted);

        CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::AlreadyExecuted);
        CAPTURE_CHECK(driver.worker_calls == 0);
    }

    // 2. Driver start failure -> StopAndUninstall cleans up driver, no Hello, Faulted
    {
        auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
        ScriptedClock clock;
        MemorySink sink;
        FakePassiveCanDriver driver;
        driver.fail_start = true;

        CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Cancelled);
        CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Faulted);
        CAPTURE_CHECK(session->LastFaultReason() == ovl::firmware::PassiveFaultReason::DriverStartFailed);
        CAPTURE_CHECK(driver.stop_calls == 1);
        CAPTURE_CHECK(!driver.driver_installed);
        CAPTURE_CHECK(!driver.driver_started);
        CAPTURE_CHECK(!driver.worker_running);

        const auto frames = ParseV11Stream(sink.bytes);
        CAPTURE_CHECK(frames.size() == 1U);
        CAPTURE_CHECK(frames[0].header.message_type == ovl::wire::MessageType::DeviceStatus);
    }

    // 3. Worker creation failure -> StopAndUninstall cleans up driver, no Hello, Faulted
    {
        auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
        ScriptedClock clock;
        MemorySink sink;
        FakePassiveCanDriver driver;
        driver.fail_worker = true;

        CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Cancelled);
        CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Faulted);
        CAPTURE_CHECK(session->LastFaultReason() == ovl::firmware::PassiveFaultReason::WorkerStartFailed);
        CAPTURE_CHECK(driver.stop_calls == 1);
        CAPTURE_CHECK(!driver.driver_installed);
        CAPTURE_CHECK(!driver.worker_running);

        const auto frames = ParseV11Stream(sink.bytes);
        CAPTURE_CHECK(frames.size() == 1U);
        CAPTURE_CHECK(frames[0].header.message_type == ovl::wire::MessageType::DeviceStatus);
    }

    // 4. Hello write failure -> StopAndUninstall stops worker (no leak), Faulted, no false ready
    {
        auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
        ScriptedClock clock;
        MemorySink sink;
        sink.fail_after_writes = 1;
        FakePassiveCanDriver driver;

        CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::WriteFailure);
        CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Faulted);
        CAPTURE_CHECK(session->State() == ovl::firmware::CaptureState::Faulted);
        CAPTURE_CHECK(session->LastFaultReason() == ovl::firmware::PassiveFaultReason::HelloWriteFailed);
        CAPTURE_CHECK(driver.worker_calls == 1);
        CAPTURE_CHECK(driver.stop_calls == 1);
        CAPTURE_CHECK(!driver.worker_running);
        CAPTURE_CHECK(!driver.driver_installed);
        CAPTURE_CHECK(sink.bytes.empty());
    }

    // 5. Two Start attempts after success -> at most one worker created
    {
        auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
        ScriptedClock clock;
        MemorySink sink;
        FakePassiveCanDriver driver;

        CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);
        CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Capturing);
        CAPTURE_CHECK(driver.worker_calls == 1);

        CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::AlreadyExecuted);
        CAPTURE_CHECK(driver.worker_calls == 1);
        driver.StopAndUninstall();
    }
}

void TestPassiveCanFramesBetweenDriverStartAndHelloReady() {
    auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
    ScriptedClock clock;
    clock.scripted_values = {1000ULL, 1200ULL};
    MemorySink sink;

    FakePassiveCanDriver driver;
    driver.session_to_push = session.get();
    ovl::firmware::CapturedCanFrame f1{};
    f1.device_ticks = 1050ULL;
    f1.can_id = 0x123U;
    f1.dlc = 2U;
    f1.data[0] = 0xAAU;
    f1.data[1] = 0x55U;
    ovl::firmware::CapturedCanFrame f2{};
    f2.device_ticks = 1100ULL;
    f2.can_id = 0x456U;
    f2.dlc = 1U;
    f2.data[0] = 0x7FU;
    driver.startup_frames = {f1, f2};

    ovl::firmware::PassiveCanSessionConfig cfg{};
    cfg.boot_id = 0x0102030405060708ULL;
    cfg.bus_id = 1U;
    cfg.heartbeat_interval_ticks = 1000000ULL;

    CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);
    CAPTURE_CHECK(driver.saw_starting_phase_in_hook);
    CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Capturing);
    CAPTURE_CHECK(session->PumpAvailable(clock, sink, {}, true) == ovl::firmware::CaptureStatus::Ok);
    driver.StopAndUninstall();

    const auto frames = ParseV11Stream(sink.bytes);
    CAPTURE_CHECK(frames.size() == 3U);
    CAPTURE_CHECK(frames[0].header.message_type == ovl::wire::MessageType::Hello);
    CAPTURE_CHECK(frames[0].header.transport_seq == 1ULL);
    CAPTURE_CHECK(frames[0].header.device_ticks == 1000ULL);
    CAPTURE_CHECK(frames[1].header.message_type == ovl::wire::MessageType::CanFrameObservation);
    CAPTURE_CHECK(frames[1].header.transport_seq == 2ULL);
    CAPTURE_CHECK(frames[1].header.device_ticks == 1050ULL);
    CAPTURE_CHECK(frames[2].header.message_type == ovl::wire::MessageType::CanFrameObservation);
    CAPTURE_CHECK(frames[2].header.transport_seq == 3ULL);
    CAPTURE_CHECK(frames[2].header.device_ticks == 1100ULL);
}

void TestPassiveCanStatusPingAcrossAllStates() {
    constexpr std::uint64_t kBootId = 0xCAFEBABE12345678ULL;
    ovl::firmware::PassiveCanSessionConfig cfg{};
    cfg.boot_id = kBootId;
    cfg.bus_id = 1U;
    cfg.heartbeat_interval_ticks = 1000000ULL;

    // 1. Idle -> DeviceStatus(TerminalComplete), 0 observations, remains Idle
    {
        auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
        ScriptedClock clock;
        MemorySink sink;
        CAPTURE_CHECK(session->HandleStatusPing(kBootId, clock, sink, {}) == ovl::firmware::CaptureStatus::Ok);
        CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Idle);
        CAPTURE_CHECK(session->State() == ovl::firmware::CaptureState::Idle);

        const auto frames = ParseV11Stream(sink.bytes);
        CAPTURE_CHECK(frames.size() == 1U);
        CAPTURE_CHECK(frames[0].header.message_type == ovl::wire::MessageType::DeviceStatus);
        ovl::wire::DeviceStatusPayload sp{};
        CAPTURE_CHECK(ovl::wire::DecodeDeviceStatusPayload(
                          frames[0].payload.data(), frames[0].header.payload_length, sp) == ovl::wire::WireStatus::Ok);
        CAPTURE_CHECK(sp.device_state == ovl::wire::DeviceState::TerminalComplete);
        CAPTURE_CHECK(sp.emitted_observations == 0ULL);
    }

    // 2. Capturing before first 1 s heartbeat -> DeviceStatus(Running) emitted immediately
    {
        auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
        ScriptedClock clock;
        clock.scripted_values = {1000ULL, 1500ULL, 1600ULL};  // < 1,000,000 us heartbeat interval
        MemorySink sink;
        FakePassiveCanDriver driver;

        CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);
        ovl::firmware::CapturedCanFrame f{};
        f.device_ticks = 1200ULL;
        f.can_id = 0x101U;
        f.dlc = 1U;
        f.data[0] = 0x42U;
        CAPTURE_CHECK(session->PushFrameFromProducer(f));

        CAPTURE_CHECK(session->HandleStatusPing(kBootId, clock, sink, {}) == ovl::firmware::CaptureStatus::Ok);
        CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Capturing);
        CAPTURE_CHECK(session->Stats().heartbeats_emitted == 0ULL);
        driver.StopAndUninstall();

        const auto frames = ParseV11Stream(sink.bytes);
        CAPTURE_CHECK(frames.size() == 3U);
        CAPTURE_CHECK(frames[0].header.message_type == ovl::wire::MessageType::Hello);
        CAPTURE_CHECK(frames[1].header.message_type == ovl::wire::MessageType::CanFrameObservation);
        CAPTURE_CHECK(frames[2].header.message_type == ovl::wire::MessageType::DeviceStatus);
        ovl::wire::DeviceStatusPayload sp{};
        CAPTURE_CHECK(ovl::wire::DecodeDeviceStatusPayload(
                          frames[2].payload.data(), frames[2].header.payload_length, sp) == ovl::wire::WireStatus::Ok);
        CAPTURE_CHECK(sp.device_state == ovl::wire::DeviceState::Running);
        CAPTURE_CHECK(sp.emitted_observations == 1ULL);
    }

    // 3. Faulted (startup failure) -> DeviceStatus(Faulted), remains Faulted, no auto-retry
    {
        auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
        ScriptedClock clock;
        MemorySink sink;
        FakePassiveCanDriver driver;
        driver.fail_install = true;

        CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Cancelled);
        sink.bytes.clear();
        CAPTURE_CHECK(session->HandleStatusPing(kBootId, clock, sink, {}) == ovl::firmware::CaptureStatus::Ok);
        CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Faulted);
        CAPTURE_CHECK(driver.install_calls == 1);

        const auto frames = ParseV11Stream(sink.bytes);
        CAPTURE_CHECK(frames.size() == 1U);
        CAPTURE_CHECK(frames[0].header.message_type == ovl::wire::MessageType::DeviceStatus);
        ovl::wire::DeviceStatusPayload sp{};
        CAPTURE_CHECK(ovl::wire::DecodeDeviceStatusPayload(
                          frames[0].payload.data(), frames[0].header.payload_length, sp) == ovl::wire::WireStatus::Ok);
        CAPTURE_CHECK(sp.device_state == ovl::wire::DeviceState::Faulted);
    }

    // 4. Starting -> DeviceStatus(Running) with 0 observations, no Hello, remains Starting
    {
        auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
        ScriptedClock clock;
        MemorySink sink;
        MemorySink ping_sink;
        FakePassiveCanDriver driver;
        driver.session_to_push = session.get();
        driver.starting_ping_clock = &clock;
        driver.starting_ping_sink = &ping_sink;

        CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);
        CAPTURE_CHECK(driver.saw_starting_phase_in_hook);
        CAPTURE_CHECK(driver.starting_ping_status == ovl::firmware::CaptureStatus::Ok);
        CAPTURE_CHECK(driver.starting_ping_phase_preserved);
        CAPTURE_CHECK(driver.worker_calls == 1);
        driver.StopAndUninstall();

        const auto ping_frames = ParseV11Stream(ping_sink.bytes);
        CAPTURE_CHECK(ping_frames.size() == 1U);
        CAPTURE_CHECK(ping_frames[0].header.message_type == ovl::wire::MessageType::DeviceStatus);
        ovl::wire::DeviceStatusPayload sp{};
        CAPTURE_CHECK(ovl::wire::DecodeDeviceStatusPayload(
                          ping_frames[0].payload.data(), ping_frames[0].header.payload_length, sp) ==
                      ovl::wire::WireStatus::Ok);
        CAPTURE_CHECK(sp.device_state == ovl::wire::DeviceState::Running);
        CAPTURE_CHECK(sp.emitted_observations == 0ULL);
        CAPTURE_CHECK(sp.dropped_observations == 0ULL);
    }

    // 5. Completed with nonzero TWAI drops -> StatusPing({}, {}) preserves cached TWAI drops
    {
        auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
        ScriptedClock clock;
        MemorySink sink;
        FakePassiveCanDriver driver;

        CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);
        ovl::firmware::CapturedCanFrame f{};
        f.device_ticks = 200ULL;
        f.can_id = 0x102U;
        f.dlc = 1U;
        f.data[0] = 0x11U;
        CAPTURE_CHECK(session->PushFrameFromProducer(f));

        ovl::firmware::TwaiErrorCounters final_counters{};
        final_counters.rx_missed_count = 4U;
        final_counters.rx_overrun_count = 2U;
        driver.StopAndUninstall();
        CAPTURE_CHECK(session->Stop(clock, sink, final_counters) == ovl::firmware::CaptureStatus::Ok);
        CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Completed);

        sink.bytes.clear();
        CAPTURE_CHECK(session->HandleStatusPing(kBootId, clock, sink, {}) == ovl::firmware::CaptureStatus::Ok);
        CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Completed);

        const auto frames = ParseV11Stream(sink.bytes);
        CAPTURE_CHECK(frames.size() == 1U);
        CAPTURE_CHECK(frames[0].header.message_type == ovl::wire::MessageType::DeviceStatus);
        ovl::wire::DeviceStatusPayload sp{};
        CAPTURE_CHECK(ovl::wire::DecodeDeviceStatusPayload(
                          frames[0].payload.data(), frames[0].header.payload_length, sp) == ovl::wire::WireStatus::Ok);
        CAPTURE_CHECK(sp.device_state == ovl::wire::DeviceState::TerminalComplete);
        CAPTURE_CHECK(sp.emitted_observations == 1ULL);
        CAPTURE_CHECK(sp.dropped_observations == 6ULL);
    }

    // 6. Faulted after runtime fault with nonzero TWAI drops -> StatusPing({}, {}) preserves cached TWAI drops
    {
        auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
        ScriptedClock clock;
        MemorySink sink;
        FakePassiveCanDriver driver;

        CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);
        ovl::firmware::TwaiErrorCounters fault_counters{};
        fault_counters.rx_missed_count = 3U;
        fault_counters.rx_overrun_count = 1U;
        clock.fail_on_read = true;
        CAPTURE_CHECK(session->PumpAvailable(clock, sink, fault_counters, false) == ovl::firmware::CaptureStatus::ClockFailure);
        CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Faulted);
        driver.StopAndUninstall();

        clock.fail_on_read = false;
        sink.bytes.clear();
        CAPTURE_CHECK(session->HandleStatusPing(kBootId, clock, sink, {}) == ovl::firmware::CaptureStatus::Ok);
        CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Faulted);

        const auto frames = ParseV11Stream(sink.bytes);
        CAPTURE_CHECK(frames.size() == 1U);
        CAPTURE_CHECK(frames[0].header.message_type == ovl::wire::MessageType::DeviceStatus);
        ovl::wire::DeviceStatusPayload sp{};
        CAPTURE_CHECK(ovl::wire::DecodeDeviceStatusPayload(
                          frames[0].payload.data(), frames[0].header.payload_length, sp) == ovl::wire::WireStatus::Ok);
        CAPTURE_CHECK(sp.device_state == ovl::wire::DeviceState::Faulted);
        CAPTURE_CHECK(sp.dropped_observations == 4ULL);
    }
}

void TestPassiveCanLateLossDuringStopDrainWindow() {
    auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
    ScriptedClock clock;
    MemorySink sink;
    FakePassiveCanDriver driver;

    ovl::firmware::PassiveCanSessionConfig cfg{};
    cfg.boot_id = 0x1122334455667788ULL;
    cfg.bus_id = 1U;
    CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);

    ovl::firmware::CapturedCanFrame f{};
    f.device_ticks = 500ULL;
    f.can_id = 0x120U;
    f.dlc = 4U;
    CAPTURE_CHECK(session->PushFrameFromProducer(f));

    // Active pump sees 1 missed frame.
    ovl::firmware::TwaiErrorCounters active_counters{};
    active_counters.rx_missed_count = 1U;
    CAPTURE_CHECK(session->PumpAvailable(clock, sink, active_counters, false) == ovl::firmware::CaptureStatus::Ok);

    // Late loss occurs during stop cutoff window before quiescence/snapshot.
    driver.final_counters.rx_missed_count = 4U;
    driver.final_counters.rx_overrun_count = 2U;
    driver.final_counters.bus_error_count = 1U;
    CAPTURE_CHECK(session->Stop(clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);
    CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Completed);

    const auto frames = ParseV11Stream(sink.bytes);
    bool saw_closing_hb = false;
    bool saw_terminal = false;
    for (const auto& df : frames) {
        if (df.header.message_type == ovl::wire::MessageType::ClockHeartbeat) {
            ovl::wire::ClockHeartbeatPayload hb{};
            CAPTURE_CHECK(ovl::wire::DecodeClockHeartbeatPayload(df.payload.data(), df.header.payload_length, hb) ==
                          ovl::wire::WireStatus::Ok);
            if (hb.twai_rx_missed_count == 4U && hb.twai_rx_overrun_count == 2U && hb.twai_bus_error_count == 1U) {
                saw_closing_hb = true;
            }
        } else if (df.header.message_type == ovl::wire::MessageType::DeviceStatus) {
            ovl::wire::DeviceStatusPayload sp{};
            CAPTURE_CHECK(ovl::wire::DecodeDeviceStatusPayload(df.payload.data(), df.header.payload_length, sp) ==
                          ovl::wire::WireStatus::Ok);
            if (sp.device_state == ovl::wire::DeviceState::TerminalComplete) {
                saw_terminal = true;
                CAPTURE_CHECK(sp.dropped_observations == 6ULL);
            }
        }
    }
    CAPTURE_CHECK(saw_closing_hb);
    CAPTURE_CHECK(saw_terminal);
}

void TestPassiveCanUnreadQueueFramesBeforeCutoff() {
    // 1. Unread frames drained from driver RX queue before uninstall -> all recovered and reconciled
    {
        auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
        ScriptedClock clock;
        MemorySink sink;
        FakePassiveCanDriver driver;
        driver.session_to_push = session.get();

        ovl::firmware::PassiveCanSessionConfig cfg{};
        cfg.boot_id = 0x2233445566778899ULL;
        cfg.bus_id = 1U;
        CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);

        for (std::uint32_t i = 0; i < 3U; ++i) {
            ovl::firmware::CapturedCanFrame f{};
            f.device_ticks = 2000ULL + i * 10ULL;
            f.can_id = 0x200U + i;
            f.dlc = 2U;
            driver.queued_driver_frames.push_back(f);
        }

        CAPTURE_CHECK(session->Stop(clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);
        CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Completed);
        CAPTURE_CHECK(session->Stats().observations_emitted == 3ULL);
    }

    // 2. Unrecovered unread driver queue frames remaining at uninstall -> accounted and Faulted, no TerminalComplete
    {
        auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
        ScriptedClock clock;
        MemorySink sink;
        FakePassiveCanDriver driver;

        ovl::firmware::PassiveCanSessionConfig cfg{};
        cfg.boot_id = 0x223344556677889AULL;
        cfg.bus_id = 1U;
        CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);

        driver.unread_rx_frames_after_drain = 5U;
        CAPTURE_CHECK(session->Stop(clock, sink, driver) == ovl::firmware::CaptureStatus::Cancelled);
        CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Faulted);
        CAPTURE_CHECK(session->LastFaultReason() == ovl::firmware::PassiveFaultReason::UnreadDriverFrames);
        CAPTURE_CHECK(session->Stats().unread_driver_frames_at_stop == 5U);

        const auto frames = ParseV11Stream(sink.bytes);
        bool saw_error = false;
        bool saw_faulted = false;
        bool saw_terminal = false;
        for (const auto& df : frames) {
            if (df.header.message_type == ovl::wire::MessageType::Error) {
                ovl::wire::ErrorPayload ep{};
                CAPTURE_CHECK(ovl::wire::DecodeErrorPayload(df.payload.data(), df.header.payload_length, ep) ==
                              ovl::wire::WireStatus::Ok);
                saw_error = (ep.error_code == ovl::firmware::kWireErrUnreadDriverFrames && ep.detail_code == 5U);
            } else if (df.header.message_type == ovl::wire::MessageType::DeviceStatus) {
                ovl::wire::DeviceStatusPayload sp{};
                CAPTURE_CHECK(ovl::wire::DecodeDeviceStatusPayload(df.payload.data(), df.header.payload_length, sp) ==
                              ovl::wire::WireStatus::Ok);
                if (sp.device_state == ovl::wire::DeviceState::Faulted) {
                    saw_faulted = true;
                    CAPTURE_CHECK(sp.dropped_observations == 5ULL);
                } else if (sp.device_state == ovl::wire::DeviceState::TerminalComplete) {
                    saw_terminal = true;
                }
            }
        }
        CAPTURE_CHECK(saw_error);
        CAPTURE_CHECK(saw_faulted);
        CAPTURE_CHECK(!saw_terminal);
    }
}

void TestPassiveCanCounterReadFailureWithholdsCleanTerminal() {
    auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
    ScriptedClock clock;
    MemorySink sink;
    FakePassiveCanDriver driver;

    ovl::firmware::PassiveCanSessionConfig cfg{};
    cfg.boot_id = 0x33445566778899AAULL;
    cfg.bus_id = 1U;
    CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);

    ovl::firmware::TwaiErrorCounters prior{};
    prior.rx_missed_count = 2U;
    prior.rx_overrun_count = 1U;
    CAPTURE_CHECK(session->PumpAvailable(clock, sink, prior, false) == ovl::firmware::CaptureStatus::Ok);

    driver.fail_counter_read = true;
    CAPTURE_CHECK(session->Stop(clock, sink, driver) == ovl::firmware::CaptureStatus::Cancelled);
    CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Faulted);
    CAPTURE_CHECK(session->LastFaultReason() == ovl::firmware::PassiveFaultReason::CounterReadFailed);

    const auto frames = ParseV11Stream(sink.bytes);
    bool saw_error = false;
    bool saw_faulted = false;
    bool saw_terminal = false;
    for (const auto& df : frames) {
        if (df.header.message_type == ovl::wire::MessageType::Error) {
            ovl::wire::ErrorPayload ep{};
            CAPTURE_CHECK(ovl::wire::DecodeErrorPayload(df.payload.data(), df.header.payload_length, ep) ==
                          ovl::wire::WireStatus::Ok);
            saw_error = (ep.error_code == ovl::firmware::kWireErrCounterReadFailed);
        } else if (df.header.message_type == ovl::wire::MessageType::DeviceStatus) {
            ovl::wire::DeviceStatusPayload sp{};
            CAPTURE_CHECK(ovl::wire::DecodeDeviceStatusPayload(df.payload.data(), df.header.payload_length, sp) ==
                          ovl::wire::WireStatus::Ok);
            if (sp.device_state == ovl::wire::DeviceState::Faulted) {
                saw_faulted = true;
                CAPTURE_CHECK(sp.dropped_observations == 3ULL);  // Preserves prior counters; never manufactures 0
            } else if (sp.device_state == ovl::wire::DeviceState::TerminalComplete) {
                saw_terminal = true;
            }
        }
    }
    CAPTURE_CHECK(saw_error);
    CAPTURE_CHECK(saw_faulted);
    CAPTURE_CHECK(!saw_terminal);
}

void TestPassiveCanBoundedQuantumUnderHighRateAndBlockedSink() {
    auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
    ScriptedClock clock;
    MemorySink sink;
    sink.max_chunk = 64U;
    FakePassiveCanDriver driver;

    ovl::firmware::PassiveCanSessionConfig cfg{};
    cfg.boot_id = 0x445566778899AABBULL;
    cfg.bus_id = 1U;
    cfg.pump_max_frames_per_call = 16U;
    cfg.pump_max_elapsed_ticks = 10000ULL;
    CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);

    for (std::uint32_t i = 0; i < 100U; ++i) {
        ovl::firmware::CapturedCanFrame f{};
        f.device_ticks = 2000ULL + i * 10ULL;
        f.can_id = 0x300U;
        f.dlc = 8U;
        CAPTURE_CHECK(session->PushFrameFromProducer(f));
    }

    // Single PumpAvailable must yield after bounded quantum (16 frames) so Stop can be serviced.
    CAPTURE_CHECK(session->PumpAvailable(clock, sink, {}, false) == ovl::firmware::CaptureStatus::Ok);
    CAPTURE_CHECK(session->Stats().observations_emitted == 16ULL);
    CAPTURE_CHECK(session->RingCountApprox() == 84U);

    // Stop drains remaining 84 frames via separate bounded final drain and completes cleanly.
    CAPTURE_CHECK(session->Stop(clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);
    CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Completed);
    CAPTURE_CHECK(session->Stats().observations_emitted == 100ULL);
    CAPTURE_CHECK(session->RingCountApprox() == 0U);
}

void TestPassiveCanOutOfOrderTicksFlaggedWithProvenance() {
    auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
    ScriptedClock clock;
    clock.scripted_values = {100ULL, 1000200ULL, 1000500ULL};
    MemorySink sink;
    FakePassiveCanDriver driver;

    ovl::firmware::PassiveCanSessionConfig cfg{};
    cfg.boot_id = 0x5566778899AABBCCULL;
    cfg.bus_id = 1U;
    cfg.heartbeat_interval_ticks = 1000000ULL;
    CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);

    ovl::firmware::CapturedCanFrame f1{};
    f1.device_ticks = 2000ULL;
    f1.can_id = 0x100U;
    f1.dlc = 1U;
    CAPTURE_CHECK(session->PushFrameFromProducer(f1));

    ovl::firmware::CapturedCanFrame f2{};
    f2.device_ticks = 1500ULL;  // Older than f1 (2000)
    f2.can_id = 0x101U;
    f2.dlc = 1U;
    CAPTURE_CHECK(session->PushFrameFromProducer(f2));

    CAPTURE_CHECK(session->PumpAvailable(clock, sink, {}, false) == ovl::firmware::CaptureStatus::Ok);

    // Heartbeat emitted at 1000200; now push queued frame with older dequeue tick 900000.
    ovl::firmware::CapturedCanFrame f3{};
    f3.device_ticks = 900000ULL;
    f3.can_id = 0x102U;
    f3.dlc = 1U;
    CAPTURE_CHECK(session->PushFrameFromProducer(f3));

    CAPTURE_CHECK(session->Stop(clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);
    CAPTURE_CHECK(session->HasTimingUncertainty());
    CAPTURE_CHECK(session->Stats().timing_uncertainty_events == 2ULL);
    CAPTURE_CHECK(session->Stats().last_raw_dequeue_ticks == 900000ULL);
    CAPTURE_CHECK(session->Stats().max_tick_inversion_ticks == 100200ULL);
}

void TestPassiveCanRejectsOversizedDlcNeverTruncates() {
    auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
    ScriptedClock clock;
    MemorySink sink;
    FakePassiveCanDriver driver;

    ovl::firmware::PassiveCanSessionConfig cfg{};
    cfg.boot_id = 0x66778899AABBCCDDULL;
    cfg.bus_id = 1U;
    CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);

    ovl::firmware::CapturedCanFrame bad{};
    bad.device_ticks = 1000ULL;
    bad.can_id = 0x155U;
    bad.dlc = 9U;
    CAPTURE_CHECK(session->PushFrameFromProducer(bad));

    CAPTURE_CHECK(session->PumpAvailable(clock, sink, {}, false) == ovl::firmware::CaptureStatus::EncodeFailure);
    CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Faulted);
    CAPTURE_CHECK(session->LastFaultReason() == ovl::firmware::PassiveFaultReason::OversizedDlc);
    CAPTURE_CHECK(session->Stats().rejected_oversized_dlc_frames == 1ULL);
    CAPTURE_CHECK(session->Stats().observations_emitted == 0ULL);

    const auto frames = ParseV11Stream(sink.bytes);
    bool saw_error = false;
    bool saw_terminal = false;
    for (const auto& df : frames) {
        if (df.header.message_type == ovl::wire::MessageType::Error) {
            ovl::wire::ErrorPayload ep{};
            CAPTURE_CHECK(ovl::wire::DecodeErrorPayload(df.payload.data(), df.header.payload_length, ep) ==
                          ovl::wire::WireStatus::Ok);
            saw_error = (ep.error_code == ovl::firmware::kWireErrOversizedDlc && ep.detail_code == 9U);
        } else if (df.header.message_type == ovl::wire::MessageType::DeviceStatus) {
            ovl::wire::DeviceStatusPayload sp{};
            CAPTURE_CHECK(ovl::wire::DecodeDeviceStatusPayload(df.payload.data(), df.header.payload_length, sp) ==
                          ovl::wire::WireStatus::Ok);
            if (sp.device_state == ovl::wire::DeviceState::TerminalComplete) {
                saw_terminal = true;
            }
        }
    }
    CAPTURE_CHECK(saw_error);
    CAPTURE_CHECK(!saw_terminal);
}

void TestPassiveCanWorkerTimeoutLatchesFaultNoStaleReuse() {
    auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
    ScriptedClock clock;
    MemorySink sink;
    FakePassiveCanDriver driver;

    ovl::firmware::PassiveCanSessionConfig cfg{};
    cfg.boot_id = 0x778899AABBCCDDEEULL;
    cfg.bus_id = 1U;
    CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);

    driver.fail_quiesce = true;
    CAPTURE_CHECK(session->Stop(clock, sink, driver) == ovl::firmware::CaptureStatus::Cancelled);
    CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Faulted);
    CAPTURE_CHECK(session->LastFaultReason() == ovl::firmware::PassiveFaultReason::WorkerQuiesceTimeout);
    CAPTURE_CHECK(session->HasUnquiescedWorker());
    CAPTURE_CHECK(driver.driver_installed);  // Never uninstalled while Core-1 worker may still write

    // Reset must refuse to re-arm while worker is unquiesced; Start must reject stale worker reuse.
    session->Reset();
    CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Faulted);
    CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::AlreadyExecuted);
}

void TestPassiveCanHostDisappearanceWatchdogStopsSafely() {
    // 1. Zero-progress watchdog in PumpAvailable
    {
        auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
        ScriptedClock clock;
        clock.scripted_values = {100ULL, 6000100ULL, 6000200ULL};
        MemorySink sink;
        FakePassiveCanDriver driver;

        ovl::firmware::PassiveCanSessionConfig cfg{};
        cfg.boot_id = 0x8899AABBCCDDEEFFULL;
        cfg.bus_id = 1U;
        cfg.heartbeat_interval_ticks = 0ULL;
        cfg.host_loss_watchdog_ticks = 5000000ULL;
        CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);

        CAPTURE_CHECK(session->PumpAvailable(clock, sink, {}, false) == ovl::firmware::CaptureStatus::WriteStalled);
        CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Faulted);
        CAPTURE_CHECK(session->LastFaultReason() == ovl::firmware::PassiveFaultReason::HostLossWatchdog);
    }

    // 2. Explicit FaultOnHostLoss (USB disconnect watchdog)
    {
        auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
        ScriptedClock clock;
        MemorySink sink;
        FakePassiveCanDriver driver;

        ovl::firmware::PassiveCanSessionConfig cfg{};
        cfg.boot_id = 0x8899AABBCCDDEEF0ULL;
        cfg.bus_id = 1U;
        CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);

        CAPTURE_CHECK(session->FaultOnHostLoss(clock, sink, driver) == ovl::firmware::CaptureStatus::WriteStalled);
        CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Faulted);
        CAPTURE_CHECK(session->LastFaultReason() == ovl::firmware::PassiveFaultReason::HostLossWatchdog);
        CAPTURE_CHECK(!driver.driver_installed);
    }
}

void TestPassiveCanNormalShutdownReconcilesAllAdmittedSequences() {
    auto session = std::make_unique<ovl::firmware::PassiveCanCaptureSession>();
    ScriptedClock clock;
    MemorySink sink;
    FakePassiveCanDriver driver;

    ovl::firmware::PassiveCanSessionConfig cfg{};
    cfg.boot_id = 0x99AABBCCDDEEFF00ULL;
    cfg.bus_id = 1U;
    cfg.pump_max_frames_per_call = 32U;
    CAPTURE_CHECK(session->Start(cfg, clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);

    constexpr std::uint32_t kTotalFrames = 150U;
    for (std::uint32_t i = 0; i < kTotalFrames; ++i) {
        ovl::firmware::CapturedCanFrame f{};
        f.device_ticks = 1000ULL + i * 50ULL;
        f.can_id = 0x400U + (i & 0xFU);
        f.dlc = 4U;
        f.data[0] = static_cast<std::uint8_t>(i & 0xFFU);
        CAPTURE_CHECK(session->PushFrameFromProducer(f));
    }

    CAPTURE_CHECK(session->PumpAvailable(clock, sink, {}, false) == ovl::firmware::CaptureStatus::Ok);
    CAPTURE_CHECK(session->PumpAvailable(clock, sink, {}, false) == ovl::firmware::CaptureStatus::Ok);
    CAPTURE_CHECK(session->Stop(clock, sink, driver) == ovl::firmware::CaptureStatus::Ok);
    CAPTURE_CHECK(session->Phase() == ovl::firmware::PassiveSessionPhase::Completed);

    const auto frames = ParseV11Stream(sink.bytes);
    std::uint64_t expected_transport_seq = 1ULL;
    std::uint64_t expected_obs_seq = 1ULL;
    bool saw_terminal = false;
    for (const auto& df : frames) {
        CAPTURE_CHECK(df.header.transport_seq == expected_transport_seq++);
        if (df.header.message_type == ovl::wire::MessageType::CanFrameObservation) {
            ovl::wire::CanFrameObservationPayload cp{};
            CAPTURE_CHECK(ovl::wire::DecodeCanFrameObservationPayload(
                              df.payload.data(), df.header.payload_length, cp) == ovl::wire::WireStatus::Ok);
            CAPTURE_CHECK(cp.observation_seq == expected_obs_seq++);
        } else if (df.header.message_type == ovl::wire::MessageType::DeviceStatus) {
            ovl::wire::DeviceStatusPayload sp{};
            CAPTURE_CHECK(ovl::wire::DecodeDeviceStatusPayload(df.payload.data(), df.header.payload_length, sp) ==
                          ovl::wire::WireStatus::Ok);
            if (sp.device_state == ovl::wire::DeviceState::TerminalComplete) {
                saw_terminal = true;
                CAPTURE_CHECK(sp.emitted_observations == kTotalFrames);
                CAPTURE_CHECK(sp.dropped_observations == 0ULL);
            }
        }
    }
    CAPTURE_CHECK(expected_obs_seq == kTotalFrames + 1ULL);
    CAPTURE_CHECK(saw_terminal);
}

}  // namespace

int main() {
    TestDeterministicAndBoundaryCaptures();
    TestInvalidConfigsClockFaultsAndOutputFailures();
    TestOneShotTriggerGateValidatesVersionOpcodeAndCrc();
    TestSpscRingBufferWrapOverflowAndConcurrentStress();
    TestCaptureControlV2ParserValidationAndResync();
    TestPassiveCanSessionBatchingHeartbeatDropTrackingAndStall();
    TestPassiveCanStartupFailureInjectionAndNoLeakedWorker();
    TestPassiveCanFramesBetweenDriverStartAndHelloReady();
    TestPassiveCanStatusPingAcrossAllStates();
    TestPassiveCanLateLossDuringStopDrainWindow();
    TestPassiveCanUnreadQueueFramesBeforeCutoff();
    TestPassiveCanCounterReadFailureWithholdsCleanTerminal();
    TestPassiveCanBoundedQuantumUnderHighRateAndBlockedSink();
    TestPassiveCanOutOfOrderTicksFlaggedWithProvenance();
    TestPassiveCanRejectsOversizedDlcNeverTruncates();
    TestPassiveCanWorkerTimeoutLatchesFaultNoStaleReuse();
    TestPassiveCanHostDisappearanceWatchdogStopsSafely();
    TestPassiveCanNormalShutdownReconcilesAllAdmittedSequences();

    if (g_failures != 0) {
        std::fprintf(stderr, "OVL firmware capture host tests FAILED (%d failures).\n", g_failures);
        return 1;
    }

    std::printf("OK: all OVL firmware capture host-native tests passed.\n");
    return 0;
}
