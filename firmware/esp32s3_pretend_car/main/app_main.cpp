// DESK BENCH ONLY. Answers as an invented car and sends traffic by itself. NEVER connect this board to a vehicle.
#include <cstdint>
#include <cstring>

#include "driver/gpio.h"
#include "driver/twai.h"
#include "esp_log.h"
#include "esp_task_wdt.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "sdkconfig.h"

#include "ovl/car/pretend_car.hpp"

namespace {

constexpr const char* kTag = "ovl_pretend_car";
constexpr gpio_num_t kCanRx = GPIO_NUM_4;
constexpr gpio_num_t kCanTx = GPIO_NUM_5;
constexpr gpio_num_t kButton = static_cast<gpio_num_t>(CONFIG_OVL_PRETEND_BUTTON_GPIO);

#if CONFIG_OVL_PRETEND_HONDA
constexpr auto kProfile = ovl::car::PretendProfile::Honda29Bit;
#else
constexpr auto kProfile = ovl::car::PretendProfile::Lexus11Bit;
#endif

void ReportChoice(const ovl::car::PretendCar& car) {
    ESP_LOGW(kTag, "fault=%s codes=%u traffic=%s", ovl::car::Name(car.Fault()),
             static_cast<unsigned>(car.StoredCodes()), ovl::car::Name(car.Traffic()));
}

}  // namespace

extern "C" void app_main(void) {
    // A real car has other modules that acknowledge. Here the only other board may be listening silently, so sending
    // must not depend on an acknowledgement: a missing one causes bus errors, and one bus error stops the reader.
    twai_general_config_t general = TWAI_GENERAL_CONFIG_DEFAULT(kCanTx, kCanRx, TWAI_MODE_NO_ACK);
    general.tx_queue_len = 16U;
    general.rx_queue_len = 64U;
    const twai_timing_config_t timing = TWAI_TIMING_CONFIG_500KBITS();
    const twai_filter_config_t filter = TWAI_FILTER_CONFIG_ACCEPT_ALL();
    ESP_ERROR_CHECK(twai_driver_install(&general, &timing, &filter));
    ESP_ERROR_CHECK(twai_start());
    ESP_ERROR_CHECK(esp_task_wdt_add(nullptr));
    ESP_LOGW(kTag, "PRETEND CAR: desk bench only, never connect to a vehicle");

    gpio_config_t button{};
    button.pin_bit_mask = 1ULL << kButton;
    button.mode = GPIO_MODE_INPUT;
    button.pull_up_en = GPIO_PULLUP_ENABLE;
    ESP_ERROR_CHECK(gpio_config(&button));

    static ovl::car::PretendCar car(kProfile, ovl::car::PretendFault::None, 1U);
    static ovl::car::PretendControls controls(car);
    ReportChoice(car);
    while (true) {
        const std::uint64_t now = static_cast<std::uint64_t>(esp_timer_get_time() / 1000);
        if (controls.Poll(gpio_get_level(kButton) == 0, now)) {
            ReportChoice(car);
        }
        twai_message_t message{};
        while (twai_receive(&message, 0) == ESP_OK) {
            if (message.rtr != 0U || message.data_length_code > 8U) {
                continue;
            }
            ovl::car::CanFrame frame{};
            frame.id = message.identifier;
            frame.extended = message.extd != 0U;
            frame.length = message.data_length_code;
            std::memcpy(frame.data.data(), message.data, message.data_length_code);
            car.Receive(frame, now);
        }
        twai_status_info_t info{};
        ESP_ERROR_CHECK(twai_get_status_info(&info));
        ovl::car::CanFrame out{};
        // Space is checked first, so a frame taken from the pretend car is never dropped.
        while (info.state == TWAI_STATE_RUNNING && info.msgs_to_tx < 8U && car.NextFrame(now, out)) {
            twai_message_t reply{};
            reply.identifier = out.id;
            reply.extd = out.extended ? 1U : 0U;
            reply.data_length_code = out.length;
            std::memcpy(reply.data, out.data.data(), out.length);
            if (twai_transmit(&reply, 0) != ESP_OK) {
                ESP_LOGE(kTag, "frame not queued");
            }
            ESP_ERROR_CHECK(twai_get_status_info(&info));
        }
        ESP_ERROR_CHECK(esp_task_wdt_reset());
        vTaskDelay(1);
    }
}
