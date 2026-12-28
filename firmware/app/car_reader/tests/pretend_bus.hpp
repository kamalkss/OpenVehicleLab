#pragma once

#include <deque>
#include <vector>

#include "ovl/car/car_bus.hpp"
#include "ovl/car/pretend_car.hpp"

namespace ovl::car {

// In-memory bus joining CarReader to PretendCar. Records every frame the reader sends.
class PretendBus final : public ICarBus {
public:
    enum class Mode { Stopped, ListenOnly, Active };

    PretendBus(PretendCar& car, ICarBoard& board) noexcept : car_(car), board_(board) {}

    bool StartListenOnly(bool extended) noexcept override { return Start(Mode::ListenOnly, extended); }
    bool StartActive(bool extended) noexcept override { return Start(Mode::Active, extended); }
    void Stop() noexcept override { mode = Mode::Stopped; }

    SendResult SendOnce(const CanFrame& frame) noexcept override {
        if (mode != Mode::Active) {
            ++illegal_sends;
            return SendResult::Failed;
        }
        if (refuse_send) {
            return SendResult::Failed;
        }
        if (lost_turns > 0) {
            --lost_turns;
            return SendResult::LostTurn;
        }
        sent.push_back(frame);
        car_.Receive(frame, board_.NowMs());
        return SendResult::Sent;
    }

    bool Receive(CanFrame& frame) noexcept override {
        if (mode == Mode::Stopped) {
            return false;
        }
        if (!extra.empty()) {
            frame = extra.front();
            extra.pop_front();
            return true;
        }
        return car_.NextFrame(board_.NowMs(), frame);
    }

    BusHealth Health() noexcept override { return health; }

    Mode mode = Mode::Stopped;
    bool refuse_start = false;
    bool refuse_send = false;
    int lost_turns = 0;
    int illegal_sends = 0;
    BusHealth health{true, false, 0U, 0U, 0U};
    std::vector<CanFrame> sent;
    std::deque<CanFrame> extra;  // Frames handed out before the car's own.

private:
    bool Start(Mode next, bool extended) noexcept {
        if (refuse_start || mode != Mode::Stopped || extended != car_.Extended()) {
            return false;
        }
        mode = next;
        return true;
    }

    PretendCar& car_;
    ICarBoard& board_;
};

}  // namespace ovl::car
