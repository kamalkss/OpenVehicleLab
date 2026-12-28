#pragma once

#include <array>
#include <cstddef>
#include <cstdint>

#include "ovl/car/car_bus.hpp"

namespace ovl::car {

enum class PretendProfile : std::uint8_t { Lexus11Bit, Honda29Bit };

// Deliberate misbehaviour, so the reader is tested against more than a perfect car.
enum class PretendFault : std::uint8_t {
    None,
    Silent,           // Nothing answers.
    GearboxSilent,    // Only the engine answers.
    WaitThenAnswer,   // NRC 0x78, then the real answer.
    WaitForever,      // NRC 0x78 and nothing more.
    Refuse,           // NRC 0x12.
    BadSequence,      // Long replies carry a wrong sequence number.
    LateAnswer,       // Answers after the reader's window has closed.
};

// How much background traffic the car sends by itself.
enum class PretendTraffic : std::uint8_t {
    Quiet,   // Replies only.
    Normal,  // 100 frames a second and the settings frame.
    Busy,    // About 2,000 frames a second and the settings frame.
};

const char* Name(PretendFault fault) noexcept;
const char* Name(PretendTraffic traffic) noexcept;

// Invented two-module car for bench and PC tests. All values are made up and describe no real vehicle.
class PretendCar {
public:
    PretendCar(PretendProfile profile, PretendFault fault, std::uint8_t stored_codes) noexcept
        : profile_(profile), fault_(fault), stored_codes_(stored_codes <= kMaxCodes ? stored_codes : kMaxCodes) {}

    void Receive(const CanFrame& frame, std::uint64_t now_ms) noexcept;
    // Returns true and fills one frame when something is due.
    bool NextFrame(std::uint64_t now_ms, CanFrame& frame) noexcept;

    bool Extended() const noexcept { return profile_ == PretendProfile::Honda29Bit; }

    // Takes a new fault, number of codes and traffic level. Unfinished replies are forgotten.
    void Configure(PretendFault fault, std::uint8_t stored_codes, PretendTraffic traffic) noexcept;
    PretendFault Fault() const noexcept { return fault_; }
    std::uint8_t StoredCodes() const noexcept { return stored_codes_; }
    PretendTraffic Traffic() const noexcept { return traffic_; }

    // Broadcast that repeats the choice: byte 0 fault, byte 1 number of codes, byte 2 traffic level.
    std::uint32_t SettingsId() const noexcept { return Extended() ? 0x12FFFF37U : 0x5A7U; }

    static constexpr std::uint8_t kMaxCodes = 30U;

private:
    static constexpr std::size_t kModules = 2U;
    static constexpr std::size_t kMaxPayload = 64U;
    struct Module {
        std::array<std::uint8_t, kMaxPayload> payload{};
        std::size_t length = 0U;
        std::size_t sent = 0U;
        std::uint8_t sequence = 0U;
        bool waiting_first = false;
        bool waiting_flow = false;
        bool streaming = false;
        bool send_wait = false;
        std::uint64_t due_ms = 0U;
    };

    std::uint32_t ReplyId(std::size_t module) const noexcept;
    std::uint32_t PhysicalId(std::size_t module) const noexcept;
    std::size_t BuildReply(std::size_t module, const std::uint8_t* request, std::size_t length, std::uint64_t now_ms,
                           std::uint8_t* out) const noexcept;

    PretendProfile profile_;
    PretendFault fault_;
    std::uint8_t stored_codes_;
    std::array<Module, kModules> modules_{};
    PretendTraffic traffic_ = PretendTraffic::Normal;
    std::uint64_t next_broadcast_ms_ = 0U;
    std::uint64_t next_settings_ms_ = 0U;
    std::uint8_t burst_left_ = 0U;
};

// One button steps through the choices. How long it is held picks which choice moves on:
// under 1 s the fault, 1 to 3 s the number of codes, 3 s or more the traffic level.
class PretendControls {
public:
    static constexpr std::uint8_t kCodeChoices[] = {1U, 2U, 3U, 20U, 0U};
    static constexpr std::uint64_t kDebounceMs = 30U;
    static constexpr std::uint64_t kCodesHoldMs = 1000U;
    static constexpr std::uint64_t kTrafficHoldMs = 3000U;

    // Sets the car to the start-up choice: no fault, one code, normal traffic.
    explicit PretendControls(PretendCar& car) noexcept;

    // Call often with the button state. Returns true when a release changed the car.
    bool Poll(bool pressed, std::uint64_t now_ms) noexcept;

private:
    void Apply() noexcept;

    PretendCar& car_;
    PretendFault fault_ = PretendFault::None;
    PretendTraffic traffic_ = PretendTraffic::Normal;
    std::size_t codes_index_ = 0U;
    bool raw_ = false;
    bool pressed_ = false;
    std::uint64_t raw_since_ms_ = 0U;
    std::uint64_t pressed_since_ms_ = 0U;
};

}  // namespace ovl::car
