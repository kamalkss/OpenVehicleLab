#include "ovl/car/pretend_car.hpp"

#include <cstring>

namespace ovl::car {
namespace {

struct Pid {
    std::uint8_t id;
    std::uint8_t length;
};

// Engine parameters the pretend car supports. The supported-value bitmaps are computed from this list.
constexpr Pid kEnginePids[] = {
    {0x01, 4}, {0x03, 2}, {0x04, 1}, {0x05, 1}, {0x06, 1}, {0x07, 1}, {0x0B, 1}, {0x0C, 2}, {0x0D, 1},
    {0x0E, 1}, {0x0F, 1}, {0x10, 2}, {0x11, 1}, {0x14, 2}, {0x1F, 2}, {0x21, 2}, {0x24, 4}, {0x2F, 1}, {0x32, 2},
    {0x33, 1}, {0x3C, 2}, {0x3E, 2}, {0x42, 2}, {0x43, 2}, {0x46, 1}, {0x49, 1}, {0x5C, 1}, {0x5E, 2},
};
constexpr Pid kGearboxPids[] = {{0x01, 4}, {0x0D, 1}};

bool Supports(std::size_t module, std::uint32_t pid, std::uint8_t& length) noexcept {
    const Pid* list = module == 0U ? kEnginePids : kGearboxPids;
    const std::size_t count =
        module == 0U ? sizeof(kEnginePids) / sizeof(Pid) : sizeof(kGearboxPids) / sizeof(Pid);
    for (std::size_t i = 0U; i < count; ++i) {
        if (list[i].id == pid) {
            length = list[i].length;
            return true;
        }
    }
    return false;
}

std::uint32_t Bitmap(std::size_t module, std::uint32_t base) noexcept {
    std::uint32_t mask = 0U;
    std::uint8_t unused = 0U;
    for (std::uint32_t bit = 0U; bit < 32U; ++bit) {
        if (Supports(module, base + 1U + bit, unused)) {
            mask |= std::uint32_t{1U} << (31U - bit);
        }
    }
    // The last bit says whether the next range exists.
    if (base < 0x40U && Bitmap(module, base + 0x20U) != 0U) {
        mask |= 1U;
    }
    return mask;
}

void PutWord(std::uint32_t value, std::uint8_t* out) noexcept {
    out[0] = static_cast<std::uint8_t>(value >> 8U);
    out[1] = static_cast<std::uint8_t>(value);
}

void PutValue(std::uint8_t pid, std::uint64_t now_ms, std::uint8_t stored_codes, std::uint8_t* out) noexcept {
    const std::uint32_t wave = static_cast<std::uint32_t>((now_ms / 20U) % 200U);
    const std::uint32_t ramp = wave < 100U ? wave : 200U - wave;  // 0..100..0 every 4 s.
    switch (pid) {
        case 0x01:
            out[0] = static_cast<std::uint8_t>((stored_codes > 0U ? 0x80U : 0U) | stored_codes);
            out[1] = 0x07;
            out[2] = 0x65;
            out[3] = 0x00;
            break;
        case 0x03: PutWord(0x0200U, out); break;
        case 0x04: out[0] = static_cast<std::uint8_t>(50U + ramp); break;
        case 0x05: out[0] = 130; break;  // 90 C
        case 0x06: out[0] = 130; break;
        case 0x07: out[0] = 126; break;
        case 0x0B: out[0] = static_cast<std::uint8_t>(30U + ramp / 2U); break;
        case 0x0C: PutWord((800U + ramp * 20U) * 4U, out); break;
        case 0x0D: out[0] = 0; break;    // Parked.
        case 0x0E: out[0] = 148; break;  // 10 degrees
        case 0x0F: out[0] = 65; break;   // 25 C
        case 0x10: PutWord(300U + ramp * 10U, out); break;
        case 0x11: out[0] = static_cast<std::uint8_t>(38U + ramp / 2U); break;
        case 0x14: out[0] = 90; out[1] = 128; break;  // 0.45 V, 0 % trim
        case 0x24: PutWord(32768U, out); PutWord(16384U, &out[2]); break;  // lambda 1.0, 2 V
        case 0x21: PutWord(0U, out); break;
        case 0x2F: out[0] = 128; break;               // about half a tank
        case 0x32: PutWord(0xFFF0U, out); break;      // -4 Pa
        case 0x33: out[0] = 101; break;
        case 0x3C: case 0x3E: PutWord(4400U, out); break;  // 400 C
        case 0x43: PutWord(128U, out); break;
        case 0x49: out[0] = static_cast<std::uint8_t>(30U + ramp / 2U); break;
        case 0x5E: PutWord(30U, out); break;          // 1.5 L/h
        case 0x1F: PutWord(static_cast<std::uint32_t>(now_ms / 1000U) & 0xFFFFU, out); break;
        case 0x42: PutWord(14100U, out); break;  // 14.1 V
        case 0x46: out[0] = 58; break;           // 18 C
        case 0x5C: out[0] = 135; break;          // 95 C
        default: break;
    }
}

}  // namespace

const char* Name(PretendFault fault) noexcept {
    switch (fault) {
        case PretendFault::None: return "none";
        case PretendFault::Silent: return "silent";
        case PretendFault::GearboxSilent: return "gearbox-silent";
        case PretendFault::WaitThenAnswer: return "wait-then-answer";
        case PretendFault::WaitForever: return "wait-forever";
        case PretendFault::Refuse: return "refuse";
        case PretendFault::BadSequence: return "bad-sequence";
        case PretendFault::LateAnswer: return "late";
    }
    return "?";
}

const char* Name(PretendTraffic traffic) noexcept {
    switch (traffic) {
        case PretendTraffic::Quiet: return "quiet";
        case PretendTraffic::Normal: return "normal";
        case PretendTraffic::Busy: return "busy";
    }
    return "?";
}

void PretendCar::Configure(PretendFault fault, std::uint8_t stored_codes, PretendTraffic traffic) noexcept {
    fault_ = fault;
    stored_codes_ = stored_codes <= kMaxCodes ? stored_codes : kMaxCodes;
    traffic_ = traffic;
    modules_ = {};
    burst_left_ = 0U;
    next_settings_ms_ = 0U;
}

PretendControls::PretendControls(PretendCar& car) noexcept : car_(car) { Apply(); }

void PretendControls::Apply() noexcept { car_.Configure(fault_, kCodeChoices[codes_index_], traffic_); }

bool PretendControls::Poll(bool pressed, std::uint64_t now_ms) noexcept {
    if (pressed != raw_) {
        raw_ = pressed;
        raw_since_ms_ = now_ms;
    }
    if (raw_ == pressed_ || now_ms - raw_since_ms_ < kDebounceMs) {
        return false;
    }
    pressed_ = raw_;
    if (pressed_) {
        pressed_since_ms_ = raw_since_ms_;
        return false;
    }
    const std::uint64_t held = raw_since_ms_ - pressed_since_ms_;
    if (held < kCodesHoldMs) {
        fault_ = static_cast<PretendFault>((static_cast<std::uint8_t>(fault_) + 1U) %
                                           (static_cast<std::uint8_t>(PretendFault::LateAnswer) + 1U));
    } else if (held < kTrafficHoldMs) {
        codes_index_ = (codes_index_ + 1U) % sizeof(kCodeChoices);
    } else {
        traffic_ = static_cast<PretendTraffic>((static_cast<std::uint8_t>(traffic_) + 1U) % 3U);
    }
    Apply();
    return true;
}

std::uint32_t PretendCar::ReplyId(std::size_t module) const noexcept {
    return Extended() ? (module == 0U ? 0x18DAF110U : 0x18DAF11EU) : 0x7E8U + static_cast<std::uint32_t>(module);
}

std::uint32_t PretendCar::PhysicalId(std::size_t module) const noexcept {
    return Extended() ? (module == 0U ? 0x18DA10F1U : 0x18DA1EF1U) : 0x7E0U + static_cast<std::uint32_t>(module);
}

std::size_t PretendCar::BuildReply(std::size_t module, const std::uint8_t* request, std::size_t length,
                                   std::uint64_t now_ms, std::uint8_t* out) const noexcept {
    const std::uint8_t service = request[0];
    if (fault_ == PretendFault::Refuse) {
        out[0] = 0x7F;
        out[1] = service;
        out[2] = 0x12;
        return 3U;
    }
    out[0] = static_cast<std::uint8_t>(service | 0x40U);

    if ((service == 0x01U && length == 2U) || (service == 0x02U && length == 3U)) {
        const std::uint8_t pid = request[1];
        std::size_t at = 1U;
        out[at++] = pid;
        std::uint32_t mask = 0U;
        bool is_mask = false;
        if (service == 0x02U) {
            if (module != 0U || stored_codes_ == 0U || request[2] != 0U) {
                return 0U;
            }
            out[at++] = 0x00;
            if (pid == 0x02U) {
                PutWord(0x0301U, &out[at]);  // P0301
                return at + 2U;
            }
            is_mask = pid == 0x00U;
            mask = 0x58100000U;  // 02, 04, 05, 0C
            if (!is_mask && pid != 0x04U && pid != 0x05U && pid != 0x0CU) {
                return 0U;
            }
        } else if ((pid & 0x1FU) == 0U) {
            is_mask = true;
            mask = pid <= 0x40U ? Bitmap(module, pid) : 0U;
        }
        if (is_mask) {
            if (mask == 0U) {
                return 0U;
            }
            PutWord(mask >> 16U, &out[at]);
            PutWord(mask & 0xFFFFU, &out[at + 2U]);
            return at + 4U;
        }
        std::uint8_t width = 0U;
        if (!Supports(module, pid, width)) {
            return 0U;
        }
        PutValue(pid, now_ms, module == 0U ? stored_codes_ : std::uint8_t{0U}, &out[at]);
        return at + width;
    }

    // The first "what do you support" lists for self-tests and module information, as a real car gives them.
    if ((service == 0x06U || service == 0x09U) && length == 2U && request[1] == 0x00U && module == 0U) {
        out[1] = 0x00;
        PutWord(service == 0x09U ? 0x1000U : 0U, &out[2]);  // Service 09: part 04 only.
        PutWord(0U, &out[4]);
        return 6U;
    }

    if (service == 0x06U && length == 2U && module == 0U) {
        const std::uint8_t monitor = request[1];
        out[1] = monitor;
        if (monitor == 0xA0U) {
            PutWord(0x7800U, &out[2]);  // Monitors A2 to A5: cylinders 1 to 4.
            PutWord(0U, &out[4]);
            return 6U;
        }
        if (monitor < 0xA2U || monitor > 0xA5U) {
            return 0U;
        }
        const std::uint8_t cylinder = static_cast<std::uint8_t>(monitor - 0xA1U);
        std::size_t at = 1U;
        for (const std::uint8_t test : {std::uint8_t{0x0B}, std::uint8_t{0x0C}}) {
            out[at++] = monitor;
            out[at++] = test;
            out[at++] = 0x24;  // Unit: plain count.
            PutWord(cylinder == 1U && stored_codes_ > 0U ? 7U : 0U, &out[at]);
            PutWord(0U, &out[at + 2U]);
            PutWord(0xFFFFU, &out[at + 4U]);
            at += 6U;
        }
        return at;
    }

    if (service == 0x09U && length == 2U && request[1] == 0x04U && module == 0U) {
        out[1] = 0x04;
        out[2] = 0x01;
        std::memcpy(&out[3], "PRETEND-CAL-0001", 16U);
        return 19U;
    }

    if (length == 1U && (service == 0x03U || service == 0x07U || service == 0x0AU)) {
        const std::uint8_t count = service == 0x03U && module == 0U ? stored_codes_ : std::uint8_t{0U};
        out[1] = count;
        for (std::size_t i = 0U; i < count; ++i) {
            out[2U + i * 2U] = 0x03;  // P0301, P0302, ...
            out[3U + i * 2U] = static_cast<std::uint8_t>(i + 1U);
        }
        return 2U + std::size_t{count} * 2U;
    }
    return 0U;
}

void PretendCar::Receive(const CanFrame& frame, std::uint64_t now_ms) noexcept {
    const std::uint32_t functional = Extended() ? 0x18DB33F1U : 0x7DFU;
    if (frame.extended != Extended() || frame.length != 8U) {
        return;
    }
    if (frame.id == functional && frame.data[0] >= 1U && frame.data[0] <= 7U) {
        for (std::size_t m = 0U; m < kModules; ++m) {
            Module& module = modules_[m];
            if (fault_ == PretendFault::LateAnswer && module.waiting_first) {
                continue;  // Still working on the previous question.
            }
            module = Module{};
            if (fault_ == PretendFault::Silent || (fault_ == PretendFault::GearboxSilent && m == 1U)) {
                continue;
            }
            module.length = BuildReply(m, &frame.data[1], frame.data[0], now_ms, module.payload.data());
            module.waiting_first = module.length > 0U;
            module.send_wait = module.length > 0U &&
                               (fault_ == PretendFault::WaitThenAnswer || fault_ == PretendFault::WaitForever);
            module.due_ms = now_ms + (fault_ == PretendFault::LateAnswer ? 200U : 5U + 3U * m);
        }
        return;
    }
    for (std::size_t m = 0U; m < kModules; ++m) {
        Module& module = modules_[m];
        if (frame.id == PhysicalId(m) && frame.data[0] == 0x30U && module.waiting_flow) {
            module.waiting_flow = false;
            module.streaming = true;
            module.due_ms = now_ms + frame.data[2];
        }
    }
}

bool PretendCar::NextFrame(std::uint64_t now_ms, CanFrame& frame) noexcept {
    frame = CanFrame{};
    frame.extended = Extended();
    frame.length = 8U;
    for (std::size_t m = 0U; m < kModules; ++m) {
        Module& module = modules_[m];
        if (!(module.waiting_first || module.streaming) || now_ms < module.due_ms) {
            continue;
        }
        frame.id = ReplyId(m);
        if (module.send_wait) {
            frame.data = {0x03, 0x7F, static_cast<std::uint8_t>(module.payload[0] & 0x3FU), 0x78, 0, 0, 0, 0};
            module.send_wait = false;
            module.waiting_first = fault_ == PretendFault::WaitThenAnswer;
            module.due_ms = now_ms + 300U;
            return true;
        }
        if (module.waiting_first) {
            module.waiting_first = false;
            if (module.length <= 7U) {
                frame.data[0] = static_cast<std::uint8_t>(module.length);
                std::memcpy(&frame.data[1], module.payload.data(), module.length);
                return true;
            }
            frame.data[0] = static_cast<std::uint8_t>(0x10U | (module.length >> 8U));
            frame.data[1] = static_cast<std::uint8_t>(module.length);
            std::memcpy(&frame.data[2], module.payload.data(), 6U);
            module.sent = 6U;
            module.sequence = 1U;
            module.waiting_flow = true;
            return true;
        }
        const std::size_t left = module.length - module.sent;
        const std::size_t carried = left < 7U ? left : 7U;
        const std::uint32_t sequence = module.sequence + (fault_ == PretendFault::BadSequence ? 3U : 0U);
        frame.data[0] = static_cast<std::uint8_t>(0x20U | (sequence & 0x0FU));
        std::memcpy(&frame.data[1], &module.payload[module.sent], carried);
        module.sent += carried;
        module.sequence = static_cast<std::uint8_t>(module.sequence + 1U);
        module.streaming = module.sent < module.length;
        module.due_ms = now_ms + 5U;
        return true;
    }
    if (traffic_ == PretendTraffic::Quiet) {
        return false;
    }
    if (now_ms >= next_settings_ms_) {
        next_settings_ms_ = now_ms + 500U;
        frame.id = SettingsId();
        frame.data = {static_cast<std::uint8_t>(fault_), stored_codes_, static_cast<std::uint8_t>(traffic_), 0, 0, 0, 0, 0};
        return true;
    }
    if (now_ms >= next_broadcast_ms_) {
        next_broadcast_ms_ = now_ms + (traffic_ == PretendTraffic::Busy ? 1U : 10U);
        burst_left_ = traffic_ == PretendTraffic::Busy ? 2U : 1U;
    }
    if (burst_left_ > 0U) {
        --burst_left_;
        // Ordinary background traffic the reader must ignore.
        frame.id = Extended() ? 0x12F85150U : 0x2C4U;
        frame.data = {0x03, 0x20, 0, 0, 0, 0, 0, static_cast<std::uint8_t>(now_ms / 10U)};
        return true;
    }
    return false;
}

}  // namespace ovl::car
