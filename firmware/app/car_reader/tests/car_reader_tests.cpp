#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <functional>
#include <set>
#include <string>
#include <vector>

#include "ovl/car/car_reader.hpp"
#include "pretend_bus.hpp"

using namespace ovl::car;

namespace {

int g_failures = 0;

#define CHECK(cond)                                                         \
    do {                                                                    \
        if (!(cond)) {                                                      \
            std::printf("  FAILED %s:%d: %s\n", __func__, __LINE__, #cond); \
            ++g_failures;                                                   \
        }                                                                   \
    } while (false)

class TestBoard final : public ICarBoard {
public:
    std::uint64_t NowMs() noexcept override { return now; }
    bool IsArmed() noexcept override { return armed; }
    bool HostConnected() noexcept override { return host; }
    std::uint64_t now = 1U;
    bool armed = true;
    bool host = true;
};

class TestSink final : public ITextSink {
public:
    bool Write(const char* text, std::size_t length) noexcept override {
        if (fail) {
            ++failed_writes;
            return false;
        }
        out.append(text, length);
        return true;
    }
    std::string out;
    bool fail = false;
    int failed_writes = 0;
};

struct Rig {
    explicit Rig(PretendProfile profile = PretendProfile::Lexus11Bit, PretendFault fault = PretendFault::None,
                 std::uint8_t codes = 1U, bool active = true, bool flow = true)
        : car(profile, fault, codes), bus(car, board), reader(bus, board, sink, Config(active, flow)) {}

    static CarReaderConfig Config(bool active, bool flow) {
        CarReaderConfig c;
        c.allow_active = active;
        c.allow_flow_control = flow;
        return c;
    }
    void Step(std::uint64_t ms) {
        for (std::uint64_t i = 0U; i < ms; ++i) {
            ++board.now;
            reader.Poll();
        }
    }
    void Type(const char* text) {
        for (const char* c = text; *c != '\0'; ++c) {
            reader.FeedByte(*c);
        }
    }
    std::string Ask(const char* command) {
        sink.out.clear();
        Type(command);
        Type("\r");
        for (int i = 0; i < 20000 && sink.out.find('>') == std::string::npos; ++i) {
            Step(1U);
        }
        return sink.out;
    }
    void Open() {
        (void)Ask("ATZ");
        (void)Ask(car.Extended() ? "ATSP7" : "ATSP6");
    }

    TestBoard board;
    TestSink sink;
    PretendCar car;
    PretendBus bus;
    CarReader reader;
};

bool Has(const std::string& text, const char* part) { return text.find(part) != std::string::npos; }

void DefaultBuildNeverTransmits() {
    Rig rig(PretendProfile::Lexus11Bit, PretendFault::None, 1U, false, false);
    rig.Open();
    CHECK(Has(rig.Ask("ATI"), "ACTIVE 0 FLOW 0"));
    for (const CarReadEntry& e : kCarReadTable) {
        CHECK(Has(rig.Ask(e.request_hex), "UNABLE TO CONNECT"));
    }
    CHECK(rig.bus.sent.empty() && rig.bus.illegal_sends == 0);
    CHECK(rig.bus.mode == PretendBus::Mode::ListenOnly);
    const CarReaderConfig defaults;
    CHECK(!defaults.allow_active && !defaults.allow_flow_control);
}

void ArmOffNeverTransmits() {
    Rig rig;
    rig.board.armed = false;
    rig.Open();
    for (const CarReadEntry& e : kCarReadTable) {
        CHECK(Has(rig.Ask(e.request_hex), "UNABLE TO CONNECT"));
    }
    CHECK(rig.bus.sent.empty());
    CHECK(rig.bus.mode == PretendBus::Mode::ListenOnly);
}

void ListensBeforeFirstRequest() {
    Rig rig;
    rig.Open();
    rig.Type("010C\r");
    rig.Step(900U);
    CHECK(rig.bus.sent.empty() && rig.bus.mode == PretendBus::Mode::ListenOnly);
    rig.Step(400U);
    CHECK(rig.bus.sent.size() == 1U);
    CHECK(Has(rig.sink.out, "7E8 04 41 0C"));
}

// Every possible 1 and 2 byte request, many 3 byte ones, and the text commands a broken or hostile host might try.
void OnlyTableRequestsReachTheBus() {
    std::set<std::string> allowed;
    for (const CarReadEntry& e : kCarReadTable) {
        allowed.insert(e.request_hex);
    }
    Rig rig(PretendProfile::Lexus11Bit, PretendFault::Silent);
    rig.Open();
    (void)rig.Ask("0100");
    rig.bus.sent.clear();
    char text[8];
    std::size_t refused = 0U;
    const auto expect_refused = [&](const char* command) {
        if (allowed.count(command) == 0U) {
            ++refused;
            CHECK(Has(rig.Ask(command), "?"));
        }
    };
    for (unsigned a = 0U; a < 256U; ++a) {
        (void)std::snprintf(text, sizeof(text), "%02X", a);
        expect_refused(text);
        for (unsigned b = 0U; b < 256U; ++b) {
            (void)std::snprintf(text, sizeof(text), "%02X%02X", a, b);
            expect_refused(text);
        }
    }
    for (unsigned b = 0U; b < 256U; ++b) {
        for (const char* service : {"01", "02", "04", "06", "09", "14", "22", "27", "2E", "31"}) {
            (void)std::snprintf(text, sizeof(text), "%s%02X00", service, b);
            expect_refused(text);
        }
    }
    for (const char* command :
         {"ATSP0", "ATSP6", "ATSH7E0", "ATMA", "STPX", "ATCAF0", "ATPP", "0100000000000000FF"}) {
        expect_refused(command);
    }
    CHECK(refused > 65000U);
    CHECK(rig.bus.sent.empty());
}

void SendsExactFrameOnceForEveryEntry() {
    for (const bool honda : {false, true}) {
        Rig rig(honda ? PretendProfile::Honda29Bit : PretendProfile::Lexus11Bit, PretendFault::Silent);
        rig.Open();
        for (const CarReadEntry& e : kCarReadTable) {
            rig.bus.sent.clear();
            CHECK(Has(rig.Ask(e.request_hex), "NO DATA"));
            CHECK(rig.bus.sent.size() == 1U);
            if (rig.bus.sent.size() != 1U) {
                continue;
            }
            const CanFrame& f = rig.bus.sent[0];
            CHECK(f.id == (honda ? 0x18DB33F1U : 0x7DFU) && f.extended == honda && f.length == 8U);
            CHECK(f.data[0] * 2U == std::strlen(e.request_hex));
            char hex[16] = {0};
            for (std::size_t i = 0U; i < f.data[0] && i < 7U; ++i) {
                (void)std::snprintf(hex + i * 2U, 3U, "%02X", f.data[1U + i]);
            }
            CHECK(std::strcmp(hex, e.request_hex) == 0);
            for (std::size_t i = f.data[0] + 1U; i < 8U; ++i) {
                CHECK(f.data[i] == 0U);
            }
        }
    }
}

void ReadsLongFaultListWithBothAddressStyles() {
    for (const bool honda : {false, true}) {
        Rig rig(honda ? PretendProfile::Honda29Bit : PretendProfile::Lexus11Bit, PretendFault::None, 20U);
        rig.Open();
        const std::string reply = rig.Ask("03");
        CHECK(Has(reply, honda ? "18DAF110 10 2A 43 14 03 01" : "7E8 10 2A 43 14 03 01"));
        CHECK(Has(reply, honda ? "18DAF110 26" : "7E8 26"));
        CHECK(Has(reply, honda ? "18DAF11E 02 43 00" : "7E9 02 43 00"));
        CHECK(rig.bus.sent.size() == 2U);
        if (rig.bus.sent.size() == 2U) {
            CHECK(rig.bus.sent[1].id == (honda ? 0x18DA10F1U : 0x7E0U) && rig.bus.sent[1].data[0] == 0x30U);
        }
    }
}

void NoFlowControlUnlessAllowed() {
    Rig rig(PretendProfile::Lexus11Bit, PretendFault::None, 20U, true, false);
    rig.Open();
    const std::string reply = rig.Ask("03");
    CHECK(Has(reply, "7E8 10 2A 43 14") && !Has(reply, "7E8 21"));
    CHECK(rig.bus.sent.size() == 1U);
}

void BackgroundTrafficIsNotPrinted() {
    Rig rig;
    rig.Open();
    const std::string reply = rig.Ask("0105");
    CHECK(Has(reply, "41 05") && !Has(reply, "2C4"));
}

void WaitRepliesAreHandled() {
    Rig answered(PretendProfile::Lexus11Bit, PretendFault::WaitThenAnswer);
    answered.Open();
    const std::string reply = answered.Ask("0105");
    CHECK(Has(reply, "7E8 03 41 05 82") && !Has(reply, "7F 01 78"));

    Rig endless(PretendProfile::Lexus11Bit, PretendFault::WaitForever);
    endless.Open();
    const std::uint64_t start = endless.board.now;
    CHECK(Has(endless.Ask("0105"), "7E8 03 7F 01 78"));
    CHECK(endless.board.now - start < 7100U);  // 1 s listening plus the 6 s limit.
    CHECK(endless.reader.TransmitPermitted());
    endless.Step(100U);
    CHECK(endless.reader.TransmitPermitted());  // A slow answer does not count as an idle host.
}

void LateReplyNeverAnswersAnotherQuestion() {
    Rig rig(PretendProfile::Lexus11Bit, PretendFault::LateAnswer);
    rig.Open();
    CHECK(Has(rig.Ask("0105"), "NO DATA"));
    CHECK(Has(rig.Ask("010C"), "NO DATA"));  // The late 0105 answer arrives inside this window.
}

void ATimedOutRequestIsNotSentAgainUntilReset() {
    // Silent car: the first try is sent, the repeat is refused without touching the bus.
    Rig silent(PretendProfile::Lexus11Bit, PretendFault::LateAnswer);
    silent.Open();
    CHECK(Has(silent.Ask("0105"), "NO DATA"));
    silent.bus.sent.clear();
    CHECK(Has(silent.Ask("0105"), "BLOCKED AFTER TIMEOUT"));
    CHECK(silent.bus.sent.empty());
    CHECK(Has(silent.Ask("010C"), "NO DATA"));  // Other requests are still asked.
    CHECK(silent.bus.sent.size() == 1U);

    // A module that said "wait" and never finished counts as a timeout too.
    Rig endless(PretendProfile::Lexus11Bit, PretendFault::WaitForever);
    endless.Open();
    CHECK(Has(endless.Ask("0105"), "7F"));
    CHECK(Has(endless.Ask("0105"), "BLOCKED AFTER TIMEOUT"));

    // An answered request may be repeated.
    Rig good;
    good.Open();
    CHECK(Has(good.Ask("0105"), "41 05"));
    CHECK(Has(good.Ask("0105"), "41 05"));

    // Only a reset by the operator clears the refusal.
    good.car.Configure(PretendFault::Silent, 1U, PretendTraffic::Normal);
    CHECK(Has(good.Ask("010C"), "NO DATA"));
    good.car.Configure(PretendFault::None, 1U, PretendTraffic::Normal);
    CHECK(Has(good.Ask("010C"), "BLOCKED AFTER TIMEOUT"));
    good.Open();
    CHECK(Has(good.Ask("010C"), "41 0C"));
}

void DamagedSequenceStopsTheReply() {
    Rig rig(PretendProfile::Lexus11Bit, PretendFault::BadSequence, 20U);
    rig.Open();
    const std::string reply = rig.Ask("03");
    CHECK(Has(reply, "7E8 24") && !Has(reply, "7E8 25") && Has(reply, ">"));
}

// The guard must hold on its own, whatever the table says.
void GuardRefusesEveryWrongLength() {
    struct Shape { std::uint8_t service; std::size_t length; };
    const Shape shapes[] = {{0x01U, 2U}, {0x02U, 3U}, {0x03U, 1U}, {0x06U, 2U}, {0x07U, 1U}, {0x09U, 2U}, {0x0AU, 1U}};
    for (const Shape& shape : shapes) {
        const std::uint8_t request[7] = {shape.service, 0x00U, 0x00U, 0U, 0U, 0U, 0U};
        for (std::size_t length = 0U; length <= 7U; ++length) {
            CHECK(IsReadOnlyRequest(request, length) == (length == shape.length));
        }
    }
    const std::uint8_t vin[2] = {0x09U, 0x02U};
    CHECK(!IsReadOnlyRequest(vin, 2U));
}

void StatusReportsLostFrames() {
    Rig rig;
    rig.Open();
    CHECK(Has(rig.Ask("OVLS"), "LOST 0"));
    rig.bus.health.lost_frames = 3U;
    rig.Step(1U);
    // The controller's counters are gone once it is stopped, as on the real board.
    rig.bus.health = BusHealth{};
    CHECK(Has(rig.Ask("OVLS"), "FAULT FRAMES-LOST"));
    CHECK(Has(rig.Ask("OVLS"), "LOST 3"));
    (void)rig.Ask("ATZ");
    CHECK(Has(rig.Ask("OVLS"), "LOST 0"));
}

void FaultLatchesUntilReset(const char* name, const std::function<void(Rig&)>& cause) {
    Rig rig;
    rig.Open();
    CHECK(Has(rig.Ask("0105"), "41 05"));
    cause(rig);
    rig.Step(2U);
    CHECK(Has(rig.Ask("OVLS"), name));
    CHECK(rig.bus.mode == PretendBus::Mode::Stopped);
    rig.bus.sent.clear();
    rig.board.armed = true;
    rig.board.host = true;
    rig.bus.health = BusHealth{true, false, 0U, 0U, 0U};
    rig.bus.refuse_send = false;
    rig.Step(20000U);
    CHECK(Has(rig.Ask("0105"), "CAN ERROR"));  // Recovered conditions alone never re-arm it.
    CHECK(Has(rig.Ask("ATSP6"), "?"));
    CHECK(rig.bus.sent.empty());
    rig.Open();
    CHECK(Has(rig.Ask("0105"), "41 05"));
}

void AllFaultsLatch() {
    FaultLatchesUntilReset("ARM-OFF", [](Rig& r) { r.board.armed = false; });
    FaultLatchesUntilReset("HOST-LOST", [](Rig& r) { r.board.host = false; });
    FaultLatchesUntilReset("BUS-ERROR", [](Rig& r) { r.bus.health.bus_errors = 1U; });
    FaultLatchesUntilReset("BUS-ERROR", [](Rig& r) { r.bus.health.bus_off = true; });
    FaultLatchesUntilReset("BUS-ERROR", [](Rig& r) { r.bus.health.valid = false; });
    FaultLatchesUntilReset("FRAMES-LOST", [](Rig& r) { r.bus.health.lost_frames = 1U; });
    FaultLatchesUntilReset("TX-FAILED", [](Rig& r) { r.bus.health.failed_transmits = 1U; });
    FaultLatchesUntilReset("TX-FAILED", [](Rig& r) {
        r.bus.refuse_send = true;
        CHECK(Has(r.Ask("010C"), "CAN ERROR"));
    });
}

void ErrorWhileListeningPreventsGoingActive() {
    Rig rig;
    rig.Open();
    rig.bus.health.bus_errors = 1U;  // For example a wrong bus speed.
    CHECK(Has(rig.Ask("0100"), "CAN ERROR"));
    CHECK(rig.bus.sent.empty() && rig.bus.mode == PretendBus::Mode::Stopped);
}

void IdleHostReturnsToListenOnly() {
    Rig rig;
    rig.Open();
    (void)rig.Ask("0105");
    CHECK(rig.reader.TransmitPermitted());
    rig.Step(5001U);
    CHECK(rig.bus.mode == PretendBus::Mode::ListenOnly && !rig.reader.TransmitPermitted());
    CHECK(Has(rig.Ask("0105"), "41 05"));
}

void HostThatStopsReadingSilencesTheReader() {
    Rig rig(PretendProfile::Lexus11Bit, PretendFault::None, 20U);
    rig.Open();
    (void)rig.Ask("0105");
    rig.bus.sent.clear();
    rig.sink.fail = true;
    rig.Type("03\r");
    rig.Step(500U);
    CHECK(rig.reader.State() == ReaderState::Faulted && rig.reader.Fault() == FaultReason::HostLost);
    // The request only: no "continue" frame after the host is gone.
    CHECK(rig.bus.sent.size() == 1U && rig.bus.illegal_sends == 0);
}

// Other traffic often wins the bus. That must not look like a fault, and must not wait forever either.
void LostTurnsAreRetriedButOnlyBriefly() {
    Rig rig;
    rig.Open();
    rig.bus.lost_turns = 5;
    CHECK(Has(rig.Ask("0105"), "41 05"));
    CHECK(rig.bus.sent.size() == 1U && rig.reader.Fault() == FaultReason::None);
    rig.bus.lost_turns = 1000000;
    CHECK(Has(rig.Ask("010C"), "CAN ERROR"));
    CHECK(rig.reader.Fault() == FaultReason::TransmitFailed && rig.bus.sent.size() == 1U);
}

void RequestsAreRateLimited() {
    Rig rig(PretendProfile::Lexus11Bit, PretendFault::Silent);
    rig.Open();
    (void)rig.Ask("0105");
    const std::uint64_t start = rig.board.now;
    for (int i = 0; i < 20; ++i) {
        // A different request each time: an unanswered one is not sent twice.
        (void)rig.Ask(kCarReadTable[20 + i].request_hex);
    }
    CHECK(rig.bus.sent.size() == 21U);
    CHECK(rig.board.now - start >= 2000U);
}

std::vector<std::string> BroadcastLines(const std::string& text) {
    std::vector<std::string> found;
    std::size_t start = 0U;
    for (std::size_t i = 0U; i < text.size(); ++i) {
        if (text[i] == '\r' || text[i] == '>') {
            if (text.compare(start, 2U, "B ") == 0 && text[i] == '\r') {
                found.push_back(text.substr(start, i - start));
            }
            start = i + 1U;
        }
    }
    return found;
}

// What the host's reply parser sees once whole broadcast lines are taken out.
std::string WithoutBroadcasts(const std::string& text) {
    std::string kept;
    std::size_t start = 0U;
    for (std::size_t i = 0U; i < text.size(); ++i) {
        if (text[i] == '\r' || text[i] == '>') {
            if (text.compare(start, 2U, "B ") != 0) {
                kept.append(text, start, i + 1U - start);
            }
            start = i + 1U;
        }
    }
    kept.append(text, start, std::string::npos);
    return kept;
}

std::size_t CountOf(const std::vector<std::string>& lines, const char* part) {
    std::size_t n = 0U;
    for (const std::string& line : lines) {
        n += Has(line, part) ? 1U : 0U;
    }
    return n;
}

CanFrame Frame(std::uint32_t id, bool extended, std::uint8_t length) {
    CanFrame f{};
    f.id = id;
    f.extended = extended;
    f.length = length;
    for (std::uint8_t i = 0U; i < length; ++i) {
        f.data[i] = static_cast<std::uint8_t>(0x11U * i);
    }
    return f;
}

void QuietCar(Rig& rig) { rig.car.Configure(PretendFault::None, 1U, PretendTraffic::Quiet); }

// A reply as the gearbox would give it, told apart from a fresh one by its value.
CanFrame GearboxReply(std::uint8_t service, std::uint8_t pid) {
    CanFrame f{};
    f.id = 0x7E9U;
    f.length = 8U;
    f.data = {0x04, service, pid, 0xAA, 0xAA};
    return f;
}

void AskOnce(Rig& rig, const char* command) {
    rig.sink.out.clear();
    rig.Type(command);
    rig.Type("\r");
}

void SilenceGearbox(Rig& rig) { rig.car.Configure(PretendFault::GearboxSilent, 1U, PretendTraffic::Quiet); }

// Asks and returns the time the request went on the bus, leaving the exchange finished.
std::uint64_t AskAndNoteSendTime(Rig& rig, const char* command) {
    const std::size_t before = rig.bus.sent.size();
    AskOnce(rig, command);
    while (rig.bus.sent.size() == before && rig.reader.Busy()) {
        rig.Step(1U);
    }
    const std::uint64_t sent = rig.board.now;
    while (rig.reader.Busy()) {
        rig.Step(1U);
    }
    return sent;
}

// The engine answers in time, the gearbox only after the window. Its reply must not answer the next ask of the same value.
void ALateSecondModuleNeverAnswersTheRepeat() {
    Rig rig;
    rig.Open();
    SilenceGearbox(rig);  // The gearbox's one frame is injected below.
    const std::uint64_t first_sent = AskAndNoteSendTime(rig, "010C");
    CHECK(Has(rig.sink.out, "7E8 04 41 0C") && !Has(rig.sink.out, "7E9"));

    AskOnce(rig, "010C");  // The host asks again at once, as it does when one value is watched.
    rig.Step(first_sent + 150U - rig.board.now);
    rig.bus.extra = {GearboxReply(0x41, 0x0C)};  // The reply to the FIRST ask, 150 ms after it.
    rig.Step(1000U);
    CHECK(!Has(rig.sink.out, "7E9"));
    CHECK(Has(rig.sink.out, "BLOCKED AFTER TIMEOUT"));
    CHECK(rig.bus.sent.size() == 1U);
}

void TheSameRequestIsNotSentTwiceWithinHalfASecond() {
    Rig rig;
    rig.Open();
    const std::uint64_t first = AskAndNoteSendTime(rig, "010C");
    const std::uint64_t other = AskAndNoteSendTime(rig, "010D");
    CHECK(other - first < 250U);  // A different request is not held back.
    const std::uint64_t again = AskAndNoteSendTime(rig, "010C");
    CHECK(Has(rig.sink.out, "41 0C"));
    CHECK(again - first == 500U);
}

void ALateReplyBlocksItsRequestWheneverItIsSeen() {
    // While nothing is being asked.
    Rig idle;
    idle.Open();
    SilenceGearbox(idle);
    (void)idle.Ask("010C");
    idle.bus.extra = {GearboxReply(0x41, 0x0C)};
    idle.Step(1U);
    CHECK(Has(idle.Ask("010C"), "BLOCKED AFTER TIMEOUT"));

    // While something else is being asked.
    Rig other;
    other.Open();
    SilenceGearbox(other);
    (void)other.Ask("010C");
    AskOnce(other, "010D");
    other.Step(50U);
    other.bus.extra = {GearboxReply(0x41, 0x0C)};
    other.Step(200U);
    CHECK(!Has(other.sink.out, "7E9"));
    CHECK(Has(other.Ask("010C"), "BLOCKED AFTER TIMEOUT"));
    CHECK(Has(other.Ask("010D"), "41 0D"));
}

void AModuleThatStopsAnsweringBlocksThatRequest() {
    for (const bool honda : {false, true}) {
        Rig rig(honda ? PretendProfile::Honda29Bit : PretendProfile::Lexus11Bit);
        rig.Open();
        CHECK(Has(rig.Ask("03"), honda ? "18DAF11E 02 43" : "7E9 02 43"));
        SilenceGearbox(rig);
        rig.Step(1000U);
        CHECK(Has(rig.Ask("03"), honda ? "18DAF110" : "7E8"));  // What did arrive is still reported.
        rig.bus.sent.clear();
        CHECK(Has(rig.Ask("03"), "BLOCKED AFTER TIMEOUT"));
        CHECK(rig.bus.sent.empty());
        rig.Open();  // Only a reset by the operator forgets which modules there were.
        CHECK(Has(rig.Ask("03"), "43"));
        rig.Step(1000U);
        CHECK(Has(rig.Ask("03"), "43"));
    }
}

// The reader remembers 16 modules. One it cannot remember cannot be missed later, so its request is not repeated.
void TooManyModulesToRememberBlocksTheRequest() {
    Rig rig(PretendProfile::Honda29Bit, PretendFault::Silent);
    rig.Open();
    const char* asks[] = {"0104", "0105", "010C"};
    const std::uint8_t pids[] = {0x04, 0x05, 0x0C};
    std::uint32_t module = 0x20U;
    for (int i = 0; i < 3; ++i) {
        AskOnce(rig, asks[i]);
        const std::size_t before = rig.bus.sent.size();
        while (rig.bus.sent.size() == before) {
            rig.Step(1U);
        }
        for (int m = 0; m < 6; ++m) {
            CanFrame f = GearboxReply(0x41, pids[i]);
            f.id = 0x18DAF100U + module++;
            f.extended = true;
            rig.bus.extra.push_back(f);
        }
        rig.Step(300U);
    }
    rig.bus.sent.clear();
    CHECK(Has(rig.Ask("010C"), "BLOCKED AFTER TIMEOUT"));  // The 17th and 18th did not fit.
    CHECK(rig.bus.sent.empty());
}

void BroadcastsAreForwardedWithTheTransmitterOff() {
    Rig rig(PretendProfile::Lexus11Bit, PretendFault::None, 1U, false, false);
    rig.board.armed = false;
    QuietCar(rig);
    rig.Open();
    CHECK(Has(rig.Ask("OVLB 1"), "OK\r\r>"));
    rig.sink.out.clear();
    rig.bus.extra = {Frame(0x2C1U, false, 8U), Frame(0x18DAF110U, true, 8U), Frame(0x001U, false, 0U)};
    rig.board.now = 12344U;
    rig.Step(1U);
    rig.bus.extra = {Frame(0x7FFU, false, 2U)};
    rig.Step(1U);
    CHECK(rig.sink.out == "B 12345 S 2C1 8 0011223344556677\rB 12345 E 18DAF110 8 0011223344556677\r"
                          "B 12345 S 001 0\rB 12346 S 7FF 2 0011\r");
    CHECK(rig.reader.State() == ReaderState::Listening && !rig.reader.TransmitPermitted());
    CHECK(rig.bus.sent.empty() && rig.bus.illegal_sends == 0 && rig.bus.mode == PretendBus::Mode::ListenOnly);
    // Asking for a value still sends nothing.
    CHECK(Has(WithoutBroadcasts(rig.Ask("010C")), "UNABLE TO CONNECT"));
    CHECK(rig.bus.sent.empty());
}

void BroadcastsNeverChangeTheReplies() {
    for (const bool honda : {false, true}) {
        for (const PretendFault fault : {PretendFault::None, PretendFault::WaitThenAnswer, PretendFault::BadSequence}) {
            Rig plain(honda ? PretendProfile::Honda29Bit : PretendProfile::Lexus11Bit, fault, 20U);
            Rig both(honda ? PretendProfile::Honda29Bit : PretendProfile::Lexus11Bit, fault, 20U);
            both.car.Configure(fault, 20U, PretendTraffic::Busy);
            plain.Open();
            both.Open();
            (void)plain.Ask("0100");
            (void)both.Ask("0100");
            CHECK(WithoutBroadcasts(both.Ask("OVLB 1")) == plain.Ask("ATE0"));
            std::size_t broadcasts = 0U;
            for (const char* ask : {"010C", "03", "0904", "0105", "FFFF"}) {
                const std::string mixed = both.Ask(ask);
                CHECK(WithoutBroadcasts(mixed) == plain.Ask(ask));
                broadcasts += BroadcastLines(mixed).size();
                CHECK(!Has(mixed, "LOST") && !Has(mixed, "GAP"));
            }
            CHECK(broadcasts > 100U);
            CHECK(both.bus.sent.size() == plain.bus.sent.size());
        }
    }
}

void EveryReplyFrameIsAlsoForwardedWithItsTime() {
    Rig rig(PretendProfile::Lexus11Bit, PretendFault::None, 20U);
    QuietCar(rig);
    rig.car.Configure(PretendFault::None, 20U, PretendTraffic::Quiet);
    rig.Open();
    (void)rig.Ask("0100");
    (void)rig.Ask("OVLB 1");
    const std::string text = rig.Ask("03");
    const std::vector<std::string> lines = BroadcastLines(text);
    CHECK(lines.size() == 8U);  // First frame, six following ones, and the gearbox.
    CHECK(CountOf(lines, " S 7E8 8 102A43140301") == 1U && CountOf(lines, " S 7E9 ") == 1U);
    CHECK(text.find("S 7E8 8 102A") < text.find("7E8 10 2A"));
    unsigned long long last = 0U;
    for (const std::string& line : lines) {
        const unsigned long long ms = std::strtoull(line.c_str() + 2, nullptr, 10);
        CHECK(ms > 0U && ms >= last && ms <= rig.board.now);
        last = ms;
    }
}

void BroadcastsAreOffUntilAskedAndAfterReset() {
    Rig rig;
    rig.Open();
    rig.sink.out.clear();
    rig.Step(100U);
    CHECK(rig.sink.out.empty());
    (void)rig.Ask("OVLB 1");
    rig.sink.out.clear();
    rig.Step(100U);
    CHECK(BroadcastLines(rig.sink.out).size() >= 10U);
    CHECK(!Has(rig.Ask("ATZ"), "B "));
    (void)rig.Ask("ATSP6");
    rig.sink.out.clear();
    rig.Step(100U);
    CHECK(rig.sink.out.empty());
    for (const char* wrong : {"OVLB", "OVLB 2", "OVLB 10", "OVLB1 1"}) {
        CHECK(Has(rig.Ask(wrong), "?"));
    }
}

void SwitchingOffReportsHowManyFramesWereForwarded() {
    Rig rig;
    QuietCar(rig);
    rig.Open();
    (void)rig.Ask("OVLB 1");
    rig.bus.extra = {Frame(1U, false, 1U), Frame(2U, false, 1U), Frame(3U, false, 1U)};
    rig.Step(5U);
    const std::string text = rig.Ask("OVLB 0");
    CHECK(Has(text, " END 3\rOK\r\r>"));
    rig.sink.out.clear();
    rig.bus.extra = {Frame(1U, false, 1U)};
    rig.Step(5U);
    CHECK(rig.sink.out.empty());
    CHECK(!Has(rig.Ask("OVLB 0"), "END"));  // Already off.
    (void)rig.Ask("OVLB 1");
    CHECK(Has(rig.Ask("OVLB 0"), " END 0\r"));  // Counts from the last switch-on.
}

void LostFramesAreAnnounced() {
    Rig rig;
    QuietCar(rig);
    rig.Open();
    (void)rig.Ask("OVLB 1");
    rig.sink.out.clear();
    rig.bus.health.lost_frames = 7U;
    rig.Step(1U);
    rig.bus.health = BusHealth{};
    CHECK(Has(rig.sink.out, " LOST 7\r") && Has(rig.sink.out, " END 0\r"));
    CHECK(rig.sink.out.find("LOST") < rig.sink.out.find("END"));
    CHECK(rig.reader.Fault() == FaultReason::FramesLost);  // ADR 0004 point 7 still applies.
    CHECK(Has(rig.Ask("OVLS"), "LOST 7"));
    CHECK(Has(rig.Ask("OVLB 1"), "CAN ERROR"));
}

// Remote frames and odd lengths cannot be passed on. They are counted, but are no reason to stop.
void FramesThatCannotBeForwardedAreCounted() {
    Rig rig;
    QuietCar(rig);
    rig.Open();
    rig.bus.health.skipped_frames = 4U;
    rig.Step(1U);
    (void)rig.Ask("OVLB 1");
    CHECK(Has(rig.Ask("OVLS"), "LOST 0"));  // Before the recording began.
    rig.sink.out.clear();
    rig.bus.health.skipped_frames = 6U;
    rig.Step(1U);
    CHECK(Has(rig.sink.out, " LOST 2\r"));
    rig.bus.health.skipped_frames = 7U;
    rig.Step(1U);
    CHECK(Has(rig.sink.out, " LOST 3\r"));  // A running total.
    CHECK(rig.reader.State() == ReaderState::Listening);
    CHECK(Has(rig.Ask("OVLS"), "LOST 3"));
}

void RestartingTheControllerIsMarkedAsAGap() {
    Rig rig;
    QuietCar(rig);
    rig.Open();
    (void)rig.Ask("OVLB 1");
    CHECK(CountOf(BroadcastLines(rig.Ask("010C")), " GAP") == 1U);  // Listening to active.
    CHECK(CountOf(BroadcastLines(rig.Ask("010C")), " GAP") == 0U);
    rig.sink.out.clear();
    rig.Step(6000U);  // Quiet host: active to listening.
    CHECK(rig.reader.State() == ReaderState::Listening && CountOf(BroadcastLines(rig.sink.out), " GAP") == 1U);
}

void AFaultEndsTheBroadcastsVisibly() {
    Rig rig;
    rig.Open();
    (void)rig.Ask("OVLB 1");
    rig.sink.out.clear();
    rig.bus.health.bus_errors = 1U;
    rig.Step(1U);
    CHECK(CountOf(BroadcastLines(rig.sink.out), " END ") == 1U);
    rig.sink.out.clear();
    rig.Step(50U);
    CHECK(rig.sink.out.empty());
}

void AHostThatStopsReadingBroadcastsSilencesTheReader() {
    for (const bool active : {false, true}) {
        Rig rig;
        QuietCar(rig);
        rig.Open();
        if (active) {
            (void)rig.Ask("0105");
        }
        (void)rig.Ask("OVLB 1");
        rig.sink.fail = true;
        rig.sink.failed_writes = 0;
        for (std::uint32_t i = 0U; i < 40U; ++i) {
            rig.bus.extra.push_back(Frame(i, false, 8U));
        }
        rig.Step(1U);
        CHECK(rig.reader.Fault() == FaultReason::HostLost && rig.bus.mode == PretendBus::Mode::Stopped);
        CHECK(rig.sink.failed_writes == 1);  // Each one can block, so there is never a second.
        rig.sink.fail = false;
        CHECK(Has(rig.Ask("OVLS"), "LOST 1"));
    }
}

}  // namespace

// Replies only: what the car sends back for one question, over a fixed stretch of time.
std::string Replies(PretendCar& car, std::uint8_t service, std::uint8_t pid, std::uint8_t length) {
    car.Configure(car.Fault(), car.StoredCodes(), PretendTraffic::Quiet);
    CanFrame ask{};
    ask.id = car.Extended() ? 0x18DB33F1U : 0x7DFU;
    ask.extended = car.Extended();
    ask.length = 8U;
    ask.data = {length, service, pid, 0, 0, 0, 0, 0};
    car.Receive(ask, 1000U);
    std::string seen;
    for (std::uint64_t now = 1000U; now < 2000U; ++now) {
        CanFrame out{};
        while (car.NextFrame(now, out)) {
            seen += std::to_string(now) + ':' + std::to_string(out.id) + ':';
            for (const std::uint8_t byte : out.data) {
                seen += std::to_string(byte) + ',';
            }
            // A first frame is followed by the permission to send the rest, as the reader would give it.
            if ((out.data[0] & 0xF0U) == 0x10U) {
                CanFrame flow{};
                flow.id = car.Extended() ? (out.id == 0x18DAF110U ? 0x18DA10F1U : 0x18DA1EF1U) : out.id - 8U;
                flow.extended = car.Extended();
                flow.length = 8U;
                flow.data = {0x30, 0, 0, 0, 0, 0, 0, 0};
                car.Receive(flow, now);
            }
        }
    }
    return seen;
}

void Press(PretendControls& controls, std::uint64_t& now, std::uint64_t held) {
    for (std::uint64_t i = 0U; i < held; ++i) {
        CHECK(!controls.Poll(true, ++now));
    }
    int changes = 0;
    for (std::uint64_t i = 0U; i < 100U; ++i) {
        changes += controls.Poll(false, ++now) ? 1 : 0;
    }
    CHECK(changes == (held >= PretendControls::kDebounceMs ? 1 : 0));
}

void ButtonStepsThroughEveryChoiceAndStartsWithoutAFault() {
    PretendCar car(PretendProfile::Lexus11Bit, PretendFault::Silent, 12U);
    PretendControls controls(car);
    std::uint64_t now = 0U;
    CHECK(car.Fault() == PretendFault::None);
    CHECK(car.StoredCodes() == 1U);
    CHECK(car.Traffic() == PretendTraffic::Normal);
    Press(controls, now, 10U);  // Contact bounce.
    CHECK(car.Fault() == PretendFault::None);

    std::set<std::string> faults;
    for (int i = 0; i < 8; ++i) {
        faults.insert(Name(car.Fault()));
        Press(controls, now, 200U);
    }
    CHECK(faults.size() == 8U);
    CHECK(car.Fault() == PretendFault::None);

    for (const unsigned expected : {2U, 3U, 20U, 0U, 1U}) {
        Press(controls, now, 1500U);
        CHECK(car.StoredCodes() == expected);
    }
    for (const PretendTraffic expected : {PretendTraffic::Busy, PretendTraffic::Quiet, PretendTraffic::Normal}) {
        Press(controls, now, 3500U);
        CHECK(car.Traffic() == expected);
    }
}

void AChosenFaultRepliesExactlyLikeTheSameCarBuiltThatWay() {
    for (const PretendProfile profile : {PretendProfile::Lexus11Bit, PretendProfile::Honda29Bit}) {
        for (int f = 0; f <= static_cast<int>(PretendFault::LateAnswer); ++f) {
            for (const std::uint8_t codes : PretendControls::kCodeChoices) {
                const auto fault = static_cast<PretendFault>(f);
                PretendCar built(profile, fault, codes);
                PretendCar switched(profile, PretendFault::None, 12U);
                (void)Replies(switched, 0x03U, 0U, 1U);  // Something left over from before.
                switched.Configure(fault, codes, PretendTraffic::Normal);
                CHECK(Replies(built, 0x01U, 0x0CU, 2U) == Replies(switched, 0x01U, 0x0CU, 2U));
                CHECK(Replies(built, 0x01U, 0x01U, 2U) == Replies(switched, 0x01U, 0x01U, 2U));
                CHECK(Replies(built, 0x03U, 0U, 1U) == Replies(switched, 0x03U, 0U, 1U));
            }
        }
    }
}

void TrafficLevelsSendWhatTheySay() {
    for (const PretendTraffic traffic : {PretendTraffic::Quiet, PretendTraffic::Normal, PretendTraffic::Busy}) {
        PretendCar car(PretendProfile::Lexus11Bit, PretendFault::None, 0U);
        car.Configure(PretendFault::Refuse, 3U, traffic);
        int background = 0;
        int settings = 0;
        for (std::uint64_t now = 1U; now <= 1000U; ++now) {
            CanFrame out{};
            while (car.NextFrame(now, out)) {
                if (out.id == car.SettingsId()) {
                    ++settings;
                    CHECK(out.data[0] == static_cast<std::uint8_t>(PretendFault::Refuse));
                    CHECK(out.data[1] == 3U);
                    CHECK(out.data[2] == static_cast<std::uint8_t>(traffic));
                } else {
                    ++background;
                }
            }
        }
        CHECK(settings == (traffic == PretendTraffic::Quiet ? 0 : 2));
        CHECK(background == (traffic == PretendTraffic::Quiet ? 0 : traffic == PretendTraffic::Normal ? 100 : 2000));
    }
}

int main() {
    DefaultBuildNeverTransmits();
    ArmOffNeverTransmits();
    ListensBeforeFirstRequest();
    OnlyTableRequestsReachTheBus();
    SendsExactFrameOnceForEveryEntry();
    ReadsLongFaultListWithBothAddressStyles();
    NoFlowControlUnlessAllowed();
    BackgroundTrafficIsNotPrinted();
    WaitRepliesAreHandled();
    LateReplyNeverAnswersAnotherQuestion();
    DamagedSequenceStopsTheReply();
    ATimedOutRequestIsNotSentAgainUntilReset();
    ALateSecondModuleNeverAnswersTheRepeat();
    TheSameRequestIsNotSentTwiceWithinHalfASecond();
    ALateReplyBlocksItsRequestWheneverItIsSeen();
    AModuleThatStopsAnsweringBlocksThatRequest();
    TooManyModulesToRememberBlocksTheRequest();
    AllFaultsLatch();
    GuardRefusesEveryWrongLength();
    StatusReportsLostFrames();
    ErrorWhileListeningPreventsGoingActive();
    IdleHostReturnsToListenOnly();
    HostThatStopsReadingSilencesTheReader();
    RequestsAreRateLimited();
    LostTurnsAreRetriedButOnlyBriefly();
    ButtonStepsThroughEveryChoiceAndStartsWithoutAFault();
    AChosenFaultRepliesExactlyLikeTheSameCarBuiltThatWay();
    TrafficLevelsSendWhatTheySay();
    BroadcastsAreForwardedWithTheTransmitterOff();
    BroadcastsNeverChangeTheReplies();
    EveryReplyFrameIsAlsoForwardedWithItsTime();
    BroadcastsAreOffUntilAskedAndAfterReset();
    SwitchingOffReportsHowManyFramesWereForwarded();
    LostFramesAreAnnounced();
    FramesThatCannotBeForwardedAreCounted();
    RestartingTheControllerIsMarkedAsAGap();
    AFaultEndsTheBroadcastsVisibly();
    AHostThatStopsReadingBroadcastsSilencesTheReader();
    if (g_failures != 0) {
        std::printf("car_reader_tests: %d FAILED\n", g_failures);
        return 1;
    }
    std::printf("car_reader_tests: all passed\n");
    return 0;
}
