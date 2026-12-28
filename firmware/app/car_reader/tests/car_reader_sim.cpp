// PC program: the real CarReader firmware logic connected to the invented PretendCar, driven over stdin/stdout.
// It opens no port and is never built for a board.
//   --witness FILE    log every start, stop and frame at the bus itself, separate from what the reader says
//   --speed N         run the reader's and the car's clock N times faster than real time (1 to 50)
//   --fault-after N   the chosen fault begins after N requests instead of at once
//   --disarm-after N  the ARM switch opens after N requests
//   --hang-after N    the program stops working after N requests, but does not exit
//   --stall MS        after each request the program is not run for MS milliseconds, as on a busy PC
//   --wrong-speed     the CAN controller counts errors as soon as it listens, as with a wrong bus speed
#ifdef _MSC_VER
#define _CRT_SECURE_NO_WARNINGS  // fopen is portable; fopen_s is not.
#endif

#include <atomic>
#include <chrono>
#include <cstdio>
#include <cstdlib>
#include <functional>
#include <limits>
#include <mutex>
#include <string>
#include <thread>

#ifdef _WIN32
#include <fcntl.h>
#include <io.h>
#endif

#include "ovl/car/car_reader.hpp"
#include "pretend_bus.hpp"

using namespace ovl::car;

namespace {

class PcBoard final : public ICarBoard {
public:
    std::uint64_t NowMs() noexcept override { return now_; }
    // Once per turn of the main loop. A board runs that loop all the time, but the PC may not run this program for a
    // while. The clock then catches up in small steps, so a reply that is due after the reader's window is never seen
    // by the reader before the window has closed. The step must stay below that lateness (80 ms for "late").
    void Tick() noexcept {
        const std::uint64_t real = static_cast<std::uint64_t>(std::chrono::duration_cast<std::chrono::microseconds>(
                                                                  std::chrono::steady_clock::now() - start_)
                                                                  .count()) *
                                       speed / 1000U +
                                   1U;
        now_ = real - now_ > kMaxStepMs ? now_ + kMaxStepMs : real;
    }
    bool IsArmed() noexcept override { return armed; }
    bool HostConnected() noexcept override { return true; }
    bool armed = true;
    std::uint64_t speed = 1U;

private:
    static constexpr std::uint64_t kMaxStepMs = 20U;  // Above the 16 ms a 1 ms sleep can take on Windows.
    std::chrono::steady_clock::time_point start_ = std::chrono::steady_clock::now();
    std::uint64_t now_ = 1U;
};

// Sits between the reader and the bus. It decides nothing about what is sent; it writes down what was.
class WitnessBus final : public ICarBus {
public:
    WitnessBus(PretendBus& bus, std::FILE* log) noexcept : bus_(bus), log_(log) {}

    bool StartListenOnly(bool extended) noexcept override {
        const bool started = bus_.StartListenOnly(extended);
        Note(started ? "START listen" : "START refused");
        return started;
    }
    bool StartActive(bool extended) noexcept override {
        const bool started = bus_.StartActive(extended);
        Note(started ? "START active" : "START refused");
        return started;
    }
    void Stop() noexcept override {
        if (bus_.mode != PretendBus::Mode::Stopped) {
            Note("STOP");
        }
        bus_.Stop();
    }
    SendResult SendOnce(const CanFrame& frame) noexcept override {
        if (before_send) {
            before_send(requests);
        }
        if (log_ != nullptr) {
            (void)std::fprintf(log_, frame.extended ? "SEND E %08lX %u " : "SEND S %03lX %u ",
                               static_cast<unsigned long>(frame.id), static_cast<unsigned>(frame.length));
            for (std::size_t i = 0U; i < frame.length; ++i) {
                (void)std::fprintf(log_, "%02X", static_cast<unsigned>(frame.data[i]));
            }
            Note("");
        }
        if ((frame.data[0] & 0xF0U) == 0U) {
            ++requests;  // Not the "continue" frames.
        }
        return bus_.SendOnce(frame);
    }
    bool Receive(CanFrame& frame) noexcept override { return bus_.Receive(frame); }
    BusHealth Health() noexcept override {
        BusHealth health = bus_.Health();
        health.bus_errors += wrong_speed ? 1U : 0U;
        return health;
    }

    std::function<void(int)> before_send;  // Gets the number of requests sent before this frame.
    int requests = 0;
    bool wrong_speed = false;

private:
    void Note(const char* text) noexcept {
        if (log_ != nullptr) {
            (void)std::fprintf(log_, "%s\n", text);
            (void)std::fflush(log_);  // The program may be killed at any time.
        }
    }

    PretendBus& bus_;
    std::FILE* log_;
};

class StdoutSink final : public ITextSink {
public:
    bool Write(const char* text, std::size_t length) noexcept override {
        return std::fwrite(text, 1U, length, stdout) == length && std::fflush(stdout) == 0;
    }
};

bool ParseFault(const std::string& name, PretendFault& fault) {
    if (name == "none") fault = PretendFault::None;
    else if (name == "silent") fault = PretendFault::Silent;
    else if (name == "gearbox-silent") fault = PretendFault::GearboxSilent;
    else if (name == "wait-then-answer") fault = PretendFault::WaitThenAnswer;
    else if (name == "wait-forever") fault = PretendFault::WaitForever;
    else if (name == "refuse") fault = PretendFault::Refuse;
    else if (name == "bad-sequence") fault = PretendFault::BadSequence;
    else if (name == "late") fault = PretendFault::LateAnswer;
    else return false;
    return true;
}

}  // namespace

int main(int argc, char** argv) {
#ifdef _WIN32
    (void)_setmode(_fileno(stdin), _O_BINARY);
    (void)_setmode(_fileno(stdout), _O_BINARY);
#endif
    PretendProfile profile = PretendProfile::Lexus11Bit;
    PretendFault fault = PretendFault::None;
    PretendTraffic traffic = PretendTraffic::Normal;
    int codes = 1;
    PcBoard board;
    CarReaderConfig config;
    std::FILE* witness = nullptr;
    constexpr int kNever = std::numeric_limits<int>::max();
    int fault_after = 0;
    int disarm_after = kNever;
    int hang_after = kNever;
    bool wrong_speed = false;
    int stall_ms = 0;
    for (int i = 1; i < argc; ++i) {
        const std::string arg = argv[i];
        const bool more = i + 1 < argc;
        if (arg == "--honda") {
            profile = PretendProfile::Honda29Bit;
        } else if (arg == "--active") {
            config.allow_active = true;
        } else if (arg == "--flow") {
            config.allow_flow_control = true;
        } else if (arg == "--disarmed") {
            board.armed = false;
        } else if (arg == "--busy") {
            traffic = PretendTraffic::Busy;
        } else if (arg == "--codes" && more) {
            codes = std::atoi(argv[++i]);
        } else if (arg == "--speed" && more) {
            const int speed = std::atoi(argv[++i]);
            if (speed < 1 || speed > 50) {
                std::fprintf(stderr, "speed must be 1..50\n");
                return 2;
            }
            board.speed = static_cast<std::uint64_t>(speed);
        } else if (arg == "--witness" && more) {
            witness = std::fopen(argv[++i], "ab");
            if (witness == nullptr) {
                std::fprintf(stderr, "cannot write the witness file\n");
                return 2;
            }
        } else if (arg == "--fault-after" && more) {
            fault_after = std::atoi(argv[++i]);
        } else if (arg == "--disarm-after" && more) {
            disarm_after = std::atoi(argv[++i]);
        } else if (arg == "--hang-after" && more) {
            hang_after = std::atoi(argv[++i]);
        } else if (arg == "--stall" && more) {
            stall_ms = std::atoi(argv[++i]);
        } else if (arg == "--wrong-speed") {
            wrong_speed = true;
        } else if (arg == "--fault" && more && ParseFault(argv[i + 1], fault)) {
            ++i;
        } else {
            std::fprintf(stderr, "unknown option\n");
            return 2;
        }
    }
    if (codes < 0 || codes > PretendCar::kMaxCodes) {
        std::fprintf(stderr, "codes must be 0..30\n");
        return 2;
    }

    PretendCar car(profile, fault, static_cast<std::uint8_t>(codes));
    car.Configure(fault_after == 0 ? fault : PretendFault::None, static_cast<std::uint8_t>(codes), traffic);
    PretendBus pretend_bus(car, board);
    WitnessBus bus(pretend_bus, witness);
    bus.wrong_speed = wrong_speed;
    bus.before_send = [&](int requests) {
        if (requests == fault_after && car.Fault() != fault) {
            car.Configure(fault, static_cast<std::uint8_t>(codes), traffic);
        }
    };
    StdoutSink sink;
    CarReader reader(bus, board, sink, config);

    std::mutex gate;
    std::string input;
    std::atomic<bool> closed{false};
    std::thread stdin_reader([&] {
        int c = 0;
        while ((c = std::getchar()) != EOF) {
            const std::lock_guard<std::mutex> lock(gate);
            input.push_back(static_cast<char>(c));
        }
        closed = true;
    });
    int stalled_after = 0;
    while (!closed) {
        board.Tick();
        std::string ready;
        {
            const std::lock_guard<std::mutex> lock(gate);
            ready.swap(input);
        }
        if (bus.requests < hang_after) {
            for (const char c : ready) {
                reader.FeedByte(c);
            }
            reader.Poll();
        }
        if (stall_ms > 0 && bus.requests != stalled_after) {
            stalled_after = bus.requests;
            std::this_thread::sleep_for(std::chrono::milliseconds(stall_ms));
        }
        board.armed = board.armed && bus.requests < disarm_after;
        if (board.speed == 1U) {
            std::this_thread::sleep_for(std::chrono::milliseconds(1));
        } else {
            std::this_thread::yield();  // A sleep can take 15 ms on Windows, which is a long time on a fast clock.
        }
    }
    stdin_reader.join();
    if (witness != nullptr) {
        (void)std::fclose(witness);
    }
    return 0;
}
