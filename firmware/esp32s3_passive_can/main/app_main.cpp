#include <atomic>
#include <cstddef>
#include <cstdint>
#include <cstring>

#include "driver/gpio.h"
#include "driver/twai.h"
#include "driver/usb_serial_jtag.h"
#include "esp_heap_caps.h"
#include "esp_idf_version.h"
#include "esp_log.h"
#include "esp_random.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"

#include "ovl/firmware/capture_control_v2.hpp"
#include "ovl/firmware/capture_interfaces.hpp"
#include "ovl/firmware/passive_can_session.hpp"

namespace {

constexpr const char* kTag = "ovl_passive_can";

// Dedicated UART0 remains reserved for boot/ROM/IDF diagnostic logs.
// Native USB Serial/JTAG carries only OVL-CAPTURE-CONTROL-2 (RX) and OVL-WIRE-1 v1.1 (TX).
constexpr std::uint32_t kUsbTxBufferBytes = 16384U;
constexpr std::uint32_t kUsbRxBufferBytes = 512U;
constexpr TickType_t kWriteTimeoutTicks = pdMS_TO_TICKS(50);
constexpr TickType_t kFlushTimeoutTicks = pdMS_TO_TICKS(250);
constexpr TickType_t kControlPollTicks = pdMS_TO_TICKS(4);

// TJA1051T/3 Pin 4 (RXD) -> GPIO4. TXD Pin 1 and S Pin 8 must remain wired to 3V3 (Silent + Recessive).
constexpr gpio_num_t kTwaiRxGpio = GPIO_NUM_4;
// Isolated dummy TWAI TX pin: ESP32-S3-WROOM-1 M0N16R8 GPIO11 (J1 pin 17).
// Non-PSRAM, non-strapping, non-USB, non-UART, output-capable, physically unconnected on header J1.
// Required because ESP-IDF twai_driver_install() rejects TWAI_IO_UNUSED (-1) via GPIO_IS_VALID_OUTPUT_GPIO
// even in TWAI_MODE_LISTEN_ONLY. Hardware silence is independently enforced by TJA1051T/3 TXD & S tied to 3V3.
constexpr gpio_num_t kTwaiIsolatedDummyTxGpio = GPIO_NUM_11;
constexpr std::uint32_t kTwaiRxQueueLen = 128U;
constexpr TickType_t kTwaiReceiveWaitTicks = pdMS_TO_TICKS(20);
constexpr std::uint32_t kRxTaskStackBytes = 4096U;
constexpr UBaseType_t kRxTaskPriority = 10U;

class EspMonotonicClock final : public ovl::firmware::IMonotonicClock {
public:
    std::uint64_t TickFrequencyHz() const noexcept override { return 1000000ULL; }
    std::uint64_t ResolutionTicks() const noexcept override { return 1ULL; }

    bool TryReadTicks(std::uint64_t& ticks_out) noexcept override {
        const std::int64_t raw = esp_timer_get_time();
        if (raw < 0) {
            return false;
        }
        ticks_out = static_cast<std::uint64_t>(raw);
        return true;
    }
};

class UsbSerialJtagByteSink final : public ovl::firmware::IByteSink {
public:
    UsbSerialJtagByteSink() noexcept = default;
    ~UsbSerialJtagByteSink() override {
        if (installed_) {
            (void)usb_serial_jtag_driver_uninstall();
        }
    }

    UsbSerialJtagByteSink(const UsbSerialJtagByteSink&) = delete;
    UsbSerialJtagByteSink& operator=(const UsbSerialJtagByteSink&) = delete;

    bool Initialize() noexcept {
        usb_serial_jtag_driver_config_t cfg{};
        cfg.tx_buffer_size = kUsbTxBufferBytes;
        cfg.rx_buffer_size = kUsbRxBufferBytes;
        if (usb_serial_jtag_driver_install(&cfg) != ESP_OK) {
            return false;
        }
        installed_ = true;
        return true;
    }

    ovl::firmware::SinkWriteResult Write(const std::uint8_t* data, std::size_t length) noexcept override {
        if (!installed_ || data == nullptr || length == 0U) {
            return {ovl::firmware::SinkWriteStatus::Error, 0U};
        }

        const int written = usb_serial_jtag_write_bytes(data, length, kWriteTimeoutTicks);
        if (written < 0) {
            return {ovl::firmware::SinkWriteStatus::Error, 0U};
        }
        return {ovl::firmware::SinkWriteStatus::Ok, static_cast<std::size_t>(written)};
    }

    bool Flush() noexcept override {
        if (!installed_) {
            return false;
        }
#if ESP_IDF_VERSION >= ESP_IDF_VERSION_VAL(5, 3, 0)
        return usb_serial_jtag_wait_tx_done(kFlushTimeoutTicks) == ESP_OK;
#else
        vTaskDelay(pdMS_TO_TICKS(20));
        return usb_serial_jtag_is_connected();
#endif
    }

private:
    bool installed_ = false;
};

// Statically allocated in .bss (~52 KB) so the 8 KB FreeRTOS task stack stays tiny.
ovl::firmware::PassiveCanCaptureSession g_can_session;
std::atomic<bool> g_rx_stop_requested{false};
std::atomic<bool> g_rx_task_active{false};
std::atomic<bool> g_rx_task_quiesced{true};
std::atomic<std::uint32_t> g_rx_non_timeout_errors{0};
TaskHandle_t g_rx_task_handle = nullptr;

std::uint64_t GenerateNonZeroBootId() noexcept {
    const std::uint64_t hi = static_cast<std::uint64_t>(esp_random());
    const std::uint64_t lo = static_cast<std::uint64_t>(esp_random());
    const std::uint64_t id = (hi << 32U) | lo;
    return id == 0ULL ? 1ULL : id;
}

void LogRuntimeResources(const char* stage) noexcept {
    const UBaseType_t stack_min_free_bytes = uxTaskGetStackHighWaterMark(nullptr);
    const std::size_t free_heap_bytes = heap_caps_get_free_size(MALLOC_CAP_8BIT);
    const std::size_t min_free_heap_bytes = heap_caps_get_minimum_free_size(MALLOC_CAP_8BIT);
    const std::size_t largest_free_block_bytes = heap_caps_get_largest_free_block(MALLOC_CAP_8BIT);
    ESP_LOGI(
        kTag,
        "resources [%s]: main_stack_hwm=%u heap_free=%u heap_min=%u heap_largest=%u",
        stage,
        static_cast<unsigned>(stack_min_free_bytes),
        static_cast<unsigned>(free_heap_bytes),
        static_cast<unsigned>(min_free_heap_bytes),
        static_cast<unsigned>(largest_free_block_bytes));
}

bool SelectTimingConfig(ovl::firmware::CanBitrateCode code, twai_timing_config_t& out) noexcept {
    switch (code) {
        case ovl::firmware::CanBitrateCode::Kbps125:
            out = TWAI_TIMING_CONFIG_125KBITS();
            return true;
        case ovl::firmware::CanBitrateCode::Kbps250:
            out = TWAI_TIMING_CONFIG_250KBITS();
            return true;
        case ovl::firmware::CanBitrateCode::Kbps500:
            out = TWAI_TIMING_CONFIG_500KBITS();
            return true;
        case ovl::firmware::CanBitrateCode::Kbps1000:
            out = TWAI_TIMING_CONFIG_1MBITS();
            return true;
        default:
            return false;
    }
}

ovl::firmware::TwaiStatusReadResult ReadTwaiCounters() noexcept {
    ovl::firmware::TwaiStatusReadResult res{};
    twai_status_info_t info{};
    if (twai_get_status_info(&info) == ESP_OK) {
        res.valid = true;
        res.counters.rx_missed_count = info.rx_missed_count;
        res.counters.rx_overrun_count = info.rx_overrun_count;
        res.counters.bus_error_count = info.bus_error_count;
        res.unread_rx_frames = info.msgs_to_rx;
    } else {
        // Never manufacture zero counters on status failure; mark unconfirmed.
        res.valid = false;
    }
    res.non_timeout_rx_errors = g_rx_non_timeout_errors.load(std::memory_order_acquire);
    return res;
}

void PopulateCapturedFrame(const twai_message_t& msg, ovl::firmware::CapturedCanFrame& frame) noexcept {
    const std::int64_t now_us = esp_timer_get_time();
    frame.device_ticks = now_us > 0 ? static_cast<std::uint64_t>(now_us) : 0ULL;
    frame.can_id = msg.identifier;
    frame.can_flags = 0U;
    if (msg.extd != 0) {
        frame.can_flags |= ovl::wire::kCanFlagExtended;
    }
    if (msg.rtr != 0) {
        frame.can_flags |= ovl::wire::kCanFlagRtr;
    }
    // Preserve raw DLC without clipping > 8 so PassiveCanCaptureSession explicitly rejects oversized DLC.
    frame.dlc = msg.data_length_code;
    if (msg.rtr == 0 &&
        msg.data_length_code > 0U &&
        msg.data_length_code <= ovl::wire::kMaxCanClassicDataBytes) {
        std::memcpy(frame.data.data(), msg.data, msg.data_length_code);
    }
}

// Core 1 real-time TWAI RX producer task: zero logging, zero heap, immediate 1 us timestamp.
void TwaiRxTask(void*) {
    g_rx_task_quiesced.store(false, std::memory_order_release);
    g_rx_task_active.store(true, std::memory_order_release);

    while (!g_rx_stop_requested.load(std::memory_order_acquire)) {
        twai_message_t msg{};
        const esp_err_t rx_err = twai_receive(&msg, kTwaiReceiveWaitTicks);
        if (rx_err == ESP_ERR_TIMEOUT) {
            continue;
        }
        if (rx_err != ESP_OK) {
            g_rx_non_timeout_errors.fetch_add(1U, std::memory_order_relaxed);
            continue;
        }

        ovl::firmware::CapturedCanFrame frame{};
        PopulateCapturedFrame(msg, frame);
        (void)g_can_session.PushFrameFromProducer(frame);
    }

    g_rx_task_active.store(false, std::memory_order_release);
    g_rx_task_quiesced.store(true, std::memory_order_release);
    g_rx_task_handle = nullptr;
    vTaskDelete(nullptr);
}

class EspTwaiPassiveDriver final : public ovl::firmware::IPassiveCanDriver {
public:
    void SetBitrate(ovl::firmware::CanBitrateCode bitrate_code) noexcept {
        bitrate_code_ = bitrate_code;
    }

    bool InstallDriver() noexcept override {
        twai_timing_config_t t_config{};
        if (!SelectTimingConfig(bitrate_code_, t_config)) {
            return false;
        }

        // Strict LISTEN_ONLY with isolated, physically unconnected dummy TX pin (GPIO11, J1 pin 17) for G1/G2 passive safety.
        twai_general_config_t g_config =
            TWAI_GENERAL_CONFIG_DEFAULT(kTwaiIsolatedDummyTxGpio, kTwaiRxGpio, TWAI_MODE_LISTEN_ONLY);
        g_config.tx_queue_len = 0U;
        g_config.rx_queue_len = kTwaiRxQueueLen;

        twai_filter_config_t f_config = TWAI_FILTER_CONFIG_ACCEPT_ALL();
        if (twai_driver_install(&g_config, &t_config, &f_config) != ESP_OK) {
            return false;
        }
        driver_installed_ = true;
        return true;
    }

    bool StartDriver() noexcept override {
        if (!driver_installed_) {
            return false;
        }
        if (twai_start() != ESP_OK) {
            return false;
        }
        driver_started_ = true;
        return true;
    }

    bool StartRxWorker() noexcept override {
        if (!driver_started_) {
            return false;
        }
        g_rx_stop_requested.store(false, std::memory_order_release);
        g_rx_task_active.store(false, std::memory_order_release);
        g_rx_task_quiesced.store(false, std::memory_order_release);
        g_rx_non_timeout_errors.store(0U, std::memory_order_release);
        const BaseType_t created = xTaskCreatePinnedToCore(
            TwaiRxTask,
            "ovl_twai_rx",
            kRxTaskStackBytes,
            nullptr,
            kRxTaskPriority,
            &g_rx_task_handle,
            1);  // Pin CAN RX strictly to Core 1
        if (created != pdPASS) {
            g_rx_task_quiesced.store(true, std::memory_order_release);
            return false;
        }
        worker_created_ = true;

        for (int wait_ms = 0; wait_ms < 250; ++wait_ms) {
            if (g_rx_task_active.load(std::memory_order_acquire)) {
                worker_started_ = true;
                return true;
            }
            vTaskDelay(pdMS_TO_TICKS(1));
        }
        return false;
    }

    ovl::firmware::TwaiStatusReadResult ReadStatus() noexcept override {
        if (!driver_installed_) {
            return ovl::firmware::TwaiStatusReadResult{};
        }
        return ReadTwaiCounters();
    }

    ovl::firmware::TwaiStopResult StopAndQuiesce() noexcept override {
        ovl::firmware::TwaiStopResult res{};
        res.cutoff_ok = true;

        // 1. Explicit acquisition cutoff: stop TWAI controller first so no new bus frames enter RX queue.
        if (driver_started_) {
            res.cutoff_ok = (twai_stop() == ESP_OK);
            driver_started_ = false;
        }

        // 2. Request Core-1 RX worker stop and wait for explicit quiescence acknowledgement.
        if (worker_created_ || worker_started_ || g_rx_task_active.load(std::memory_order_acquire)) {
            g_rx_stop_requested.store(true, std::memory_order_release);
            for (int wait_ms = 0; wait_ms < 250; ++wait_ms) {
                if (!g_rx_task_active.load(std::memory_order_acquire) &&
                    g_rx_task_quiesced.load(std::memory_order_acquire)) {
                    break;
                }
                vTaskDelay(pdMS_TO_TICKS(1));
            }
            const bool quiesced =
                !g_rx_task_active.load(std::memory_order_acquire) &&
                g_rx_task_quiesced.load(std::memory_order_acquire);
            if (!quiesced && worker_started_) {
                // Worker missed deadline: never uninstall TWAI while Core-1 producer might still write.
                res.worker_quiesced = false;
                res.counters_valid = false;
                res.uninstall_ok = false;
                return res;
            }
            if (!worker_started_ &&
                !g_rx_task_active.load(std::memory_order_acquire) &&
                g_rx_task_handle != nullptr) {
                vTaskDelete(g_rx_task_handle);
                g_rx_task_handle = nullptr;
                g_rx_task_quiesced.store(true, std::memory_order_release);
            }
            worker_created_ = false;
            worker_started_ = false;
        }
        res.worker_quiesced = true;

        // 3. Account for/drain any unread driver RX queue frames before uninstall (producer is quiesced).
        if (driver_installed_) {
            for (std::uint32_t i = 0; i < kTwaiRxQueueLen; ++i) {
                twai_message_t msg{};
                const esp_err_t rx_err = twai_receive(&msg, 0);
                if (rx_err == ESP_ERR_TIMEOUT) {
                    break;
                }
                if (rx_err != ESP_OK) {
                    g_rx_non_timeout_errors.fetch_add(1U, std::memory_order_relaxed);
                    break;
                }
                ovl::firmware::CapturedCanFrame frame{};
                PopulateCapturedFrame(msg, frame);
                (void)g_can_session.PushFrameFromProducer(frame);
            }

            // 4. Snapshot final TWAI counters AFTER producer quiescence and BEFORE twai_driver_uninstall().
            const ovl::firmware::TwaiStatusReadResult st = ReadTwaiCounters();
            res.counters_valid = st.valid;
            res.counters = st.counters;
            res.unread_rx_frames = st.unread_rx_frames;
            res.non_timeout_rx_errors = st.non_timeout_rx_errors;

            // 5. Uninstall TWAI driver now that producer is quiesced and counters are snapshotted.
            res.uninstall_ok = (twai_driver_uninstall() == ESP_OK);
            driver_installed_ = false;
        } else {
            res.counters_valid = true;
            res.uninstall_ok = true;
        }

        return res;
    }

    void StopAndUninstall() noexcept override {
        (void)StopAndQuiesce();
    }

private:
    ovl::firmware::CanBitrateCode bitrate_code_ = ovl::firmware::CanBitrateCode::Kbps500;
    bool driver_installed_ = false;
    bool driver_started_ = false;
    bool worker_created_ = false;
    bool worker_started_ = false;
};

}  // namespace

extern "C" void app_main(void) {
    EspMonotonicClock clock;
    UsbSerialJtagByteSink sink;

    if (!sink.Initialize()) {
        ESP_LOGE(kTag, "USB Serial/JTAG driver installation failed; halting idle.");
        while (true) {
            vTaskDelay(pdMS_TO_TICKS(1000));
        }
    }

    const std::uint64_t boot_id = GenerateNonZeroBootId();
    ESP_LOGI(
        kTag,
        "OpenVehicleLab ESP32-S3 Passive CAN firmware booted IDLE (boot_id=0x%016llx, TWAI listen-only, G1-G5 unpassed).",
        static_cast<unsigned long long>(boot_id));
    LogRuntimeResources("idle-boot");

    ovl::firmware::CaptureControlV2Parser control_parser;
    EspTwaiPassiveDriver twai_driver;
    std::uint8_t rx_buf[64]{};
    bool session_active = false;
    std::uint64_t last_host_connected_ticks = 0ULL;
    std::uint64_t host_loss_watchdog_ticks = ovl::firmware::kDefaultHostLossWatchdogTicks;

    while (true) {
        const int bytes_read = usb_serial_jtag_read_bytes(rx_buf, sizeof(rx_buf), kControlPollTicks);
        if (bytes_read > 0) {
            for (int i = 0; i < bytes_read; ++i) {
                ovl::firmware::CaptureControlV2Command cmd{};
                const ovl::firmware::CaptureControlV2ParseStatus parse_status =
                    control_parser.FeedByte(rx_buf[i], cmd);
                if (parse_status != ovl::firmware::CaptureControlV2ParseStatus::CommandReady) {
                    continue;
                }

                if (cmd.opcode == ovl::firmware::CaptureControlV2Opcode::StartPassiveCanListenOnly) {
                    if (g_can_session.Phase() != ovl::firmware::PassiveSessionPhase::Idle) {
                        ESP_LOGW(
                            kTag,
                            "Rejected StartPassiveCanListenOnly while session phase=%u.",
                            static_cast<unsigned>(g_can_session.Phase()));
                        continue;
                    }

                    ESP_LOGI(
                        kTag,
                        "Starting passive TWAI listen-only capture (bitrate_code=%u bus_id=%u).",
                        static_cast<unsigned>(cmd.bitrate_code),
                        static_cast<unsigned>(cmd.bus_id));
                    ovl::firmware::PassiveCanSessionConfig cfg{};
                    cfg.boot_id = boot_id;
                    cfg.bus_id = cmd.bus_id;
                    cfg.max_zero_progress_retries = 8U;
                    cfg.batch_flush_threshold_bytes = 3500U;
                    cfg.heartbeat_interval_ticks = 1000000ULL;

                    twai_driver.SetBitrate(cmd.bitrate_code);
                    const ovl::firmware::CaptureStatus start_status =
                        g_can_session.Start(cfg, clock, sink, twai_driver);
                    if (start_status != ovl::firmware::CaptureStatus::Ok) {
                        ESP_LOGE(
                            kTag,
                            "PassiveCanCaptureSession::Start failed (status=%u, fault=%u); latching Faulted.",
                            static_cast<unsigned>(start_status),
                            static_cast<unsigned>(g_can_session.LastFaultReason()));
                        LogRuntimeResources("after-start-fault");
                        continue;
                    }

                    session_active = true;
                    host_loss_watchdog_ticks = cfg.host_loss_watchdog_ticks;
                    (void)clock.TryReadTicks(last_host_connected_ticks);
                } else if (cmd.opcode == ovl::firmware::CaptureControlV2Opcode::StopCapture && session_active) {
                    ESP_LOGI(kTag, "Received StopCapture; executing cutoff, quiescing worker, and draining ring.");
                    (void)g_can_session.Stop(clock, sink, twai_driver);
                    session_active = false;
                    LogRuntimeResources("after-stop");
                } else if (cmd.opcode == ovl::firmware::CaptureControlV2Opcode::StatusPing) {
                    const ovl::firmware::TwaiStatusReadResult ping_st =
                        session_active ? ReadTwaiCounters() : ovl::firmware::TwaiStatusReadResult{};
                    const ovl::firmware::TwaiErrorCounters ping_counters =
                        ping_st.valid ? ping_st.counters : g_can_session.LastTwaiCounters();
                    if (g_can_session.HandleStatusPing(boot_id, clock, sink, ping_counters) !=
                            ovl::firmware::CaptureStatus::Ok &&
                        session_active) {
                        (void)twai_driver.StopAndQuiesce();
                        session_active = false;
                        LogRuntimeResources("after-ping-fault");
                    }
                }
            }
        }

        if (session_active) {
            std::uint64_t now_ticks = 0ULL;
            if (clock.TryReadTicks(now_ticks)) {
                if (usb_serial_jtag_is_connected()) {
                    last_host_connected_ticks = now_ticks;
                } else if (host_loss_watchdog_ticks > 0ULL &&
                           now_ticks >= last_host_connected_ticks &&
                           (now_ticks - last_host_connected_ticks) >= host_loss_watchdog_ticks) {
                    ESP_LOGW(kTag, "Host USB connection lost past watchdog deadline; stopping capture safely.");
                    (void)g_can_session.FaultOnHostLoss(clock, sink, twai_driver);
                    session_active = false;
                    LogRuntimeResources("after-host-loss-watchdog");
                    continue;
                }
            }

            const ovl::firmware::TwaiStatusReadResult st = ReadTwaiCounters();
            if (!st.valid) {
                ESP_LOGE(kTag, "twai_get_status_info failed during active capture; latching Faulted.");
                (void)g_can_session.Stop(clock, sink, twai_driver);
                session_active = false;
                LogRuntimeResources("after-counter-read-fault");
                continue;
            }

            const ovl::firmware::CaptureStatus pump_status =
                g_can_session.PumpAvailable(clock, sink, st.counters, true);
            if (pump_status != ovl::firmware::CaptureStatus::Ok) {
                ESP_LOGW(
                    kTag,
                    "Passive CAN transport stopped (status=%u, fault=%u, drops=%llu); shutting down TWAI cleanly.",
                    static_cast<unsigned>(pump_status),
                    static_cast<unsigned>(g_can_session.LastFaultReason()),
                    static_cast<unsigned long long>(g_can_session.DroppedRingFrames()));
                (void)twai_driver.StopAndQuiesce();
                session_active = false;
                LogRuntimeResources("after-fault");
            }
        }
    }
}
