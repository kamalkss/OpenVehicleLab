#include <cstddef>
#include <cstdint>

#include "driver/usb_serial_jtag.h"
#include "esp_heap_caps.h"
#include "esp_log.h"
#include "esp_random.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"

#include "ovl/firmware/capture_interfaces.hpp"
#include "ovl/firmware/capture_trigger.hpp"
#include "ovl/firmware/synthetic_capture_session.hpp"

namespace {

constexpr const char* kTag = "ovl_synth";
constexpr std::uint32_t kUsbTxBufferBytes = 2048U;
constexpr std::uint32_t kUsbRxBufferBytes = 256U;
constexpr TickType_t kWriteTimeoutTicks = pdMS_TO_TICKS(100);
constexpr TickType_t kFlushTimeoutTicks = pdMS_TO_TICKS(250);
constexpr TickType_t kControlReadTimeoutTicks = pdMS_TO_TICKS(100);
constexpr std::uint32_t kSyntheticObservationCount = 2U;

/// ESP32-S3 SYSTIMER monotonic microsecond clock wrapper (1 MHz, 1 us resolution).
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

/// Bounded RAII byte sink over the ESP32-S3 integrated USB Serial/JTAG controller.
/// UART0 remains reserved for boot/ROM/IDF diagnostic console output.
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

        return usb_serial_jtag_wait_tx_done(kFlushTimeoutTicks) == ESP_OK;
    }

private:
    bool installed_ = false;
};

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
        "runtime resources [%s]: app_main_min_free_stack_bytes=%u heap_8bit_free_bytes=%u "
        "heap_8bit_min_free_bytes=%u heap_8bit_largest_free_block_bytes=%u",
        stage,
        static_cast<unsigned>(stack_min_free_bytes),
        static_cast<unsigned>(free_heap_bytes),
        static_cast<unsigned>(min_free_heap_bytes),
        static_cast<unsigned>(largest_free_block_bytes));
}

}  // namespace

extern "C" void app_main(void) {
    EspMonotonicClock clock;
    UsbSerialJtagByteSink sink;

    if (!sink.Initialize()) {
        ESP_LOGE(kTag, "USB Serial/JTAG driver installation failed; remaining idle.");
        while (true) {
            vTaskDelay(pdMS_TO_TICKS(1000));
        }
    }

    const std::uint64_t boot_id = GenerateNonZeroBootId();
    ESP_LOGI(
        kTag,
        "OpenVehicleLab ESP32-S3 firmware booted idle; awaiting one explicit synthetic capture request "
        "(boot_id=0x%016llx, G1-G5 unpassed).",
        static_cast<unsigned long long>(boot_id));
    LogRuntimeResources("idle-before-capture");

    ovl::firmware::CaptureTriggerGate trigger_gate;
    std::uint8_t control_buffer[32]{};
    while (true) {
        const int bytes_read = usb_serial_jtag_read_bytes(
            control_buffer,
            sizeof(control_buffer),
            kControlReadTimeoutTicks);
        if (bytes_read < 0) {
            ESP_LOGW(kTag, "USB control read failed; capture remains idle or completed.");
            vTaskDelay(pdMS_TO_TICKS(100));
            continue;
        }

        for (int i = 0; i < bytes_read; ++i) {
            const ovl::firmware::CaptureTriggerResult trigger =
                trigger_gate.FeedByte(control_buffer[i]);
            if (trigger == ovl::firmware::CaptureTriggerResult::IgnoredInvalid) {
                ESP_LOGW(kTag, "Ignored malformed or unsupported synthetic capture request.");
                continue;
            }

            if (trigger == ovl::firmware::CaptureTriggerResult::RejectedRepeated) {
                ESP_LOGW(kTag, "Rejected repeated synthetic capture request for this boot.");
                continue;
            }

            if (trigger != ovl::firmware::CaptureTriggerResult::StartCapture) {
                continue;
            }

            ESP_LOGI(kTag, "Accepted one explicit synthetic capture request.");
            ovl::firmware::CaptureConfig cfg{};
            cfg.boot_id = boot_id;
            cfg.seed = 1ULL;
            cfg.observation_count = kSyntheticObservationCount;
            cfg.max_zero_progress_retries = 4U;

            ovl::firmware::SyntheticCaptureSession session(cfg);
            const ovl::firmware::CaptureStatus status = session.RunOnce(clock, sink);
            const ovl::firmware::CaptureStats& stats = session.Stats();
            ESP_LOGI(
                kTag,
                "One-shot synthetic capture finished: status=%u accepted_frames=%llu "
                "accepted_observations=%llu transport_accepted_bytes=%llu; flush success does not prove host receipt.",
                static_cast<unsigned>(status),
                static_cast<unsigned long long>(stats.frames_written),
                static_cast<unsigned long long>(stats.observations_emitted),
                static_cast<unsigned long long>(stats.bytes_written));
            LogRuntimeResources("after-one-shot-capture");
        }
    }
}
