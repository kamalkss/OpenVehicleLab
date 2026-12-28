// Car reader for ESP32-S3 + CAN Pal (TJA1051T/3). See README.md for wiring and the open safety items.
// All decisions live in the portable CarReader; this file only connects it to the chip.
#include <cstddef>
#include <cstdint>
#include <cstring>

#include "driver/gpio.h"
#include "driver/twai.h"
#include "driver/usb_serial_jtag.h"
#include "esp_log.h"
#include "esp_system.h"
#include "esp_task_wdt.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "sdkconfig.h"

#include "ovl/car/car_reader.hpp"

namespace {

constexpr const char* kTag = "ovl_car_reader";

constexpr gpio_num_t kCanRx = GPIO_NUM_4;
constexpr gpio_num_t kCanTx = GPIO_NUM_5;
// Must keep toggling or the external cut-off circuit returns the transceiver to silent mode.
// Never drive it from a timer or PWM: a hung program would then keep it alive.
constexpr gpio_num_t kHeartbeat = GPIO_NUM_6;
// Closed switch pulls it low. An open switch or a broken wire reads as disarmed.
constexpr gpio_num_t kArmSwitch = GPIO_NUM_7;

constexpr std::uint32_t kRxQueueLength = 128U;
constexpr TickType_t kUsbWriteTimeout = pdMS_TO_TICKS(20);

void IdlePinsRecessive() noexcept {
    gpio_set_level(kCanTx, 1);
    gpio_reset_pin(kCanTx);  // Pull-up on, detached from the CAN controller.
    gpio_set_level(kCanTx, 1);
    gpio_set_direction(kCanTx, GPIO_MODE_OUTPUT);
}

#if CONFIG_OVL_CAR_ACTIVE_READS
constexpr int kTransceiverWakeMs = 20;
constexpr std::int64_t kSendTimeoutUs = 10000;

void Beat() noexcept {
    static int level = 0;
    level ^= 1;
    gpio_set_level(kHeartbeat, level);
}
#endif

class TwaiBus final : public ovl::car::ICarBus {
public:
    bool StartListenOnly(bool) noexcept override {
        return Start(TWAI_MODE_LISTEN_ONLY, 0U);
    }

    bool StartActive(bool) noexcept override {
#if CONFIG_OVL_CAR_ACTIVE_READS
        // Let the cut-off circuit release the transceiver while the TX pin is still held recessive.
        for (int i = 0; i < kTransceiverWakeMs; ++i) {
            Beat();
            vTaskDelay(pdMS_TO_TICKS(1));
        }
        return Start(TWAI_MODE_NORMAL, 1U);
#else
        return false;
#endif
    }

    void Stop() noexcept override {
        if (installed_) {
            (void)twai_stop();  // Fails harmlessly when the controller is already bus-off.
            if (twai_driver_uninstall() != ESP_OK) {
                esp_restart();  // Never carry on with a controller in an unknown state.
            }
            installed_ = false;
        }
        IdlePinsRecessive();
    }

    ovl::car::SendResult SendOnce(const ovl::car::CanFrame& frame) noexcept override {
#if CONFIG_OVL_CAR_ACTIVE_READS
        twai_status_info_t before{};
        if (!installed_ || frame.length > 8U || twai_get_status_info(&before) != ESP_OK) {
            return ovl::car::SendResult::Failed;
        }
        twai_message_t message{};
        message.identifier = frame.id;
        message.extd = frame.extended ? 1U : 0U;
        message.ss = 1U;  // One attempt. The controller must not repeat it by itself.
        message.data_length_code = frame.length;
        std::memcpy(message.data, frame.data.data(), frame.length);
        if (twai_transmit(&message, 0) != ESP_OK) {
            return ovl::car::SendResult::Failed;
        }
        const std::int64_t start = esp_timer_get_time();
        while (esp_timer_get_time() - start < kSendTimeoutUs) {
            twai_status_info_t now{};
            if (twai_get_status_info(&now) != ESP_OK || now.state != TWAI_STATE_RUNNING) {
                return ovl::car::SendResult::Failed;
            }
            if (now.msgs_to_tx == 0U) {
                if (now.tx_failed_count == before.tx_failed_count) {
                    return ovl::car::SendResult::Sent;
                }
                return now.arb_lost_count != before.arb_lost_count && now.bus_error_count == before.bus_error_count
                           ? ovl::car::SendResult::LostTurn
                           : ovl::car::SendResult::Failed;
            }
            Beat();
            vTaskDelay(1);
        }
#else
        (void)frame;
#endif
        return ovl::car::SendResult::Failed;
    }

    bool Receive(ovl::car::CanFrame& frame) noexcept override {
        twai_message_t message{};
        while (installed_ && twai_receive(&message, 0) == ESP_OK) {
            if (message.rtr != 0U || message.data_length_code > 8U) {
                ++skipped_;
                continue;
            }
            frame.id = message.identifier;
            frame.extended = message.extd != 0U;
            frame.length = message.data_length_code;
            std::memcpy(frame.data.data(), message.data, message.data_length_code);
            return true;
        }
        return false;
    }

    ovl::car::BusHealth Health() noexcept override {
        ovl::car::BusHealth health{};
        twai_status_info_t info{};
        if (!installed_ || twai_get_status_info(&info) != ESP_OK) {
            return health;
        }
        health.valid = true;
        health.bus_off = info.state != TWAI_STATE_RUNNING;
        health.bus_errors = info.bus_error_count;
        health.lost_frames = info.rx_missed_count + info.rx_overrun_count;
        health.skipped_frames = skipped_;
        // The driver counts a lost turn as a failed transmit as well.
        health.failed_transmits =
            info.tx_failed_count > info.arb_lost_count ? info.tx_failed_count - info.arb_lost_count : 0U;
        return health;
    }

private:
    // A fresh install per start gives zeroed counters, so every fault belongs to the current connection.
    bool Start(twai_mode_t mode, std::uint32_t tx_queue) noexcept {
        if (installed_) {
            return false;
        }
        twai_general_config_t general = TWAI_GENERAL_CONFIG_DEFAULT(kCanTx, kCanRx, mode);
        general.tx_queue_len = tx_queue;
        general.rx_queue_len = kRxQueueLength;
        const twai_timing_config_t timing = TWAI_TIMING_CONFIG_500KBITS();  // Both supported cars. Never searched.
        const twai_filter_config_t filter = TWAI_FILTER_CONFIG_ACCEPT_ALL();
        if (twai_driver_install(&general, &timing, &filter) != ESP_OK) {
            IdlePinsRecessive();
            return false;
        }
        installed_ = true;
        skipped_ = 0U;
        if (twai_start() != ESP_OK) {
            Stop();
            return false;
        }
        return true;
    }

    bool installed_ = false;
    std::uint32_t skipped_ = 0U;
};

class Board final : public ovl::car::ICarBoard {
public:
    std::uint64_t NowMs() noexcept override { return static_cast<std::uint64_t>(esp_timer_get_time() / 1000); }
    bool IsArmed() noexcept override { return gpio_get_level(kArmSwitch) == 0; }
    bool HostConnected() noexcept override { return usb_serial_jtag_is_connected(); }
};

class UsbText final : public ovl::car::ITextSink {
public:
    bool Write(const char* text, std::size_t length) noexcept override {
        return length == 0U || usb_serial_jtag_write_bytes(text, length, kUsbWriteTimeout) == static_cast<int>(length);
    }
};

}  // namespace

extern "C" void app_main(void) {
    IdlePinsRecessive();
    gpio_reset_pin(kHeartbeat);
    gpio_set_level(kHeartbeat, 0);
    gpio_set_direction(kHeartbeat, GPIO_MODE_OUTPUT);
    gpio_reset_pin(kArmSwitch);
    gpio_set_direction(kArmSwitch, GPIO_MODE_INPUT);
    gpio_set_pull_mode(kArmSwitch, GPIO_PULLUP_ONLY);

    usb_serial_jtag_driver_config_t usb{};
    usb.tx_buffer_size = 32768U;  // About 0.2 s of a full 500 kbit/s bus while the PC is busy.
    usb.rx_buffer_size = 256U;
    ESP_ERROR_CHECK(usb_serial_jtag_driver_install(&usb));
    ESP_ERROR_CHECK(esp_task_wdt_add(nullptr));

    ovl::car::CarReaderConfig config{};
#if CONFIG_OVL_CAR_ACTIVE_READS
    config.allow_active = true;
#endif
#if CONFIG_OVL_CAR_FLOW_CONTROL
    config.allow_flow_control = true;
#endif

    static TwaiBus bus;
    static Board board;
    static UsbText text;
    static ovl::car::CarReader reader(bus, board, text, config);
    ESP_LOGI(kTag, "ready active=%d flow=%d", config.allow_active ? 1 : 0, config.allow_flow_control ? 1 : 0);

    while (true) {
        char input[32];
        const int count = usb_serial_jtag_read_bytes(input, sizeof(input), 0);
        for (int i = 0; i < count; ++i) {
            reader.FeedByte(input[i]);
        }
        reader.Poll();
#if CONFIG_OVL_CAR_ACTIVE_READS
        if (reader.TransmitPermitted()) {
            Beat();
        }
#endif
        ESP_ERROR_CHECK(esp_task_wdt_reset());
        vTaskDelay(1);
    }
}
