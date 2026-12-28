/**
 * BENCH-ONLY CAN BUS TEST GENERATOR (NODE B) — FOR ISOLATED GATE G1 BENCH ONLY.
 * NEVER CONNECT A DEVICE RUNNING THIS FIRMWARE TO ANY VEHICLE OBD-II / CAN BUS.
 *
 * Uses TWAI_MODE_NO_ACK at 500 kbps so passive silent Node A (which transmits zero ACKs)
 * does not trigger ACK-error retransmission storms on an isolated 2-node bench bus.
 */

#include <cstdint>

#include "driver/gpio.h"
#include "driver/twai.h"
#include "esp_log.h"
#include "esp_random.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"

namespace {

constexpr const char* kTag = "ovl_bench_tx";
constexpr gpio_num_t kBenchTxGpio = GPIO_NUM_5;
constexpr gpio_num_t kBenchRxGpio = GPIO_NUM_4;
// SAFETY.md: no indefinite retries. After this many consecutive failed transmits the generator halts for good
// (no automatic re-arm); a reset or reflash is required to transmit again.
constexpr std::uint32_t kMaxConsecutiveTxFailures = 50U;

[[noreturn]] void HaltGenerator(const char* reason) {
    ESP_LOGE(kTag, "BENCH GENERATOR HALTED: %s. No further transmission until reset/reflash.", reason);
    while (true) {
        vTaskDelay(pdMS_TO_TICKS(1000));
    }
}

// Simulated drive for the isolated bench. IDs and layouts are invented; they belong to no real vehicle.
struct CarState {
    std::uint32_t rpm = 850U;
    std::uint32_t speed_kmh_x100 = 0U;
    std::uint32_t throttle_pct = 0U;
    std::uint32_t gear = 0U;
    std::uint32_t coolant_c = 25U;
};

constexpr std::uint32_t kTickMs = 10U;
constexpr std::uint32_t kDriveCycleTicks = 6000U;  // 60 s: idle, accelerate, cruise, brake, repeat.

// Advances the model by one tick. `noise` is a small random value that keeps readings from looking frozen.
void StepCar(CarState& car, std::uint32_t tick, std::uint32_t noise) {
    const std::uint32_t phase = tick % kDriveCycleTicks;
    if (phase < 500U) {  // idle
        car.throttle_pct = 0U;
        car.speed_kmh_x100 = 0U;
    } else if (phase < 2500U) {  // accelerate to about 100 km/h
        car.throttle_pct = 35U + (noise % 8U);
        car.speed_kmh_x100 += 5U;
    } else if (phase < 4500U) {  // cruise
        car.throttle_pct = 16U + (noise % 5U);
    } else if (phase < 5700U) {  // brake to a stop
        car.throttle_pct = 0U;
        car.speed_kmh_x100 = car.speed_kmh_x100 > 9U ? car.speed_kmh_x100 - 9U : 0U;
    } else {
        car.throttle_pct = 0U;
        car.speed_kmh_x100 = 0U;
    }

    const std::uint32_t speed = car.speed_kmh_x100 / 100U;
    if (speed == 0U) {
        car.gear = 0U;
        car.rpm = 830U + (noise % 40U);
    } else {
        car.gear = speed < 20U ? 1U : speed < 35U ? 2U : speed < 55U ? 3U : speed < 80U ? 4U : 5U;
        constexpr std::uint32_t kRpmPerKmh[6] = {0U, 130U, 80U, 55U, 40U, 30U};
        const std::uint32_t rpm = speed * kRpmPerKmh[car.gear];
        car.rpm = (rpm < 900U ? 900U : rpm) + (noise % 25U);
    }

    if ((tick % 100U) == 99U && car.coolant_c < 90U) {
        ++car.coolant_c;  // warms up by 1 degree per second
    }
}

constexpr std::uint8_t Byte(std::uint32_t value, std::uint32_t shift) {
    return static_cast<std::uint8_t>((value >> shift) & 0xFFU);
}

}  // namespace

extern "C" void app_main(void) {
    twai_general_config_t g_config = TWAI_GENERAL_CONFIG_DEFAULT(kBenchTxGpio, kBenchRxGpio, TWAI_MODE_NO_ACK);
    twai_timing_config_t t_config = TWAI_TIMING_CONFIG_500KBITS();
    twai_filter_config_t f_config = TWAI_FILTER_CONFIG_ACCEPT_ALL();

    if (twai_driver_install(&g_config, &t_config, &f_config) != ESP_OK || twai_start() != ESP_OK) {
        ESP_LOGE(kTag, "Bench TWAI generator failed to start; halting.");
        while (true) {
            vTaskDelay(pdMS_TO_TICKS(1000));
        }
    }

    ESP_LOGW(
        kTag,
        "BENCH-ONLY CAN GENERATOR active (500 kbps, NO_ACK, TX=GPIO5 RX=GPIO4). NEVER connect to a vehicle.");

    std::uint32_t seq = 0U;
    std::uint32_t consecutive_failures = 0U;
    // Records the outcome of one transmit; a run of failures halts the generator instead of retrying forever.
    auto transmit = [&consecutive_failures](twai_message_t* msg) {
        if (twai_transmit(msg, pdMS_TO_TICKS(5)) == ESP_OK) {
            consecutive_failures = 0U;
        } else if (++consecutive_failures >= kMaxConsecutiveTxFailures) {
            HaltGenerator("too many consecutive TX failures (bus error or no bus)");
        }
    };

    CarState car{};
    TickType_t last_wake = xTaskGetTickCount();
    while (true) {
        StepCar(car, seq, esp_random());

        auto send = [&transmit](std::uint32_t id, std::uint8_t dlc, const std::uint8_t (&data)[8], bool extended) {
            twai_message_t msg{};
            msg.identifier = id;
            msg.extd = extended ? 1U : 0U;
            msg.data_length_code = dlc;
            for (std::uint8_t i = 0U; i < dlc; ++i) {
                msg.data[i] = data[i];
            }
            transmit(&msg);
        };

        const std::uint32_t rpm_x4 = car.rpm * 4U;
        const std::uint32_t speed = car.speed_kmh_x100 / 100U;

        // Engine, every 10 ms: rolling counter, RPM*4 (big-endian), throttle %.
        const std::uint8_t engine[8] = {Byte(seq, 0U), Byte(seq, 8U), Byte(rpm_x4, 8U), Byte(rpm_x4, 0U),
                                        Byte(car.throttle_pct, 0U), 0U, 0U, 0U};
        send(0x100U, 8U, engine, false);

        // Road speed and gear, every 20 ms: km/h*100 (big-endian), gear.
        if ((seq % 2U) == 0U) {
            const std::uint8_t road[8] = {Byte(car.speed_kmh_x100, 8U), Byte(car.speed_kmh_x100, 0U),
                                          Byte(car.gear, 0U), 0U, 0U, 0U, 0U, 0U};
            send(0x200U, 4U, road, false);
        }

        // Coolant temperature (+40 offset) and fuel level, every 500 ms.
        if ((seq % 50U) == 0U) {
            const std::uint8_t body[8] = {Byte(car.coolant_c + 40U, 0U), 68U, 0U, 0U, 0U, 0U, 0U, 0U};
            send(0x300U, 2U, body, false);
        }

        // OBD-II style mode 01 answers on a 29-bit ID, one PID every 100 ms: RPM, speed, coolant.
        if ((seq % 10U) == 0U) {
            const std::uint32_t pid_slot = (seq / 10U) % 3U;
            if (pid_slot == 0U) {
                const std::uint8_t reply[8] = {0x04U, 0x41U, 0x0CU, Byte(rpm_x4, 8U), Byte(rpm_x4, 0U), 0U, 0U, 0U};
                send(0x18DAF110U, 8U, reply, true);
            } else if (pid_slot == 1U) {
                const std::uint8_t reply[8] = {0x03U, 0x41U, 0x0DU, Byte(speed, 0U), 0U, 0U, 0U, 0U};
                send(0x18DAF110U, 8U, reply, true);
            } else {
                const std::uint8_t reply[8] = {0x03U, 0x41U, 0x05U, Byte(car.coolant_c + 40U, 0U), 0U, 0U, 0U, 0U};
                send(0x18DAF110U, 8U, reply, true);
            }
        }

        ++seq;
        vTaskDelayUntil(&last_wake, pdMS_TO_TICKS(kTickMs));
    }
}
