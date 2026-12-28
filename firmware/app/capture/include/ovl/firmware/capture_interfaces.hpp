#pragma once

#include <cstddef>
#include <cstdint>

namespace ovl::firmware {

enum class SinkWriteStatus : std::uint8_t {
    Ok = 0,
    Error = 1,
};

struct SinkWriteResult {
    SinkWriteStatus status = SinkWriteStatus::Error;
    std::size_t bytes_written = 0;
};

/// Abstract monotonic hardware or synthetic clock source (no ESP-IDF dependency).
class IMonotonicClock {
public:
    virtual ~IMonotonicClock() = default;

    virtual std::uint64_t TickFrequencyHz() const noexcept = 0;
    virtual std::uint64_t ResolutionTicks() const noexcept = 0;
    virtual bool TryReadTicks(std::uint64_t& ticks_out) noexcept = 0;
};

/// Abstract bounded byte output sink (no OS serial or hardware assumptions).
class IByteSink {
public:
    virtual ~IByteSink() = default;

    virtual SinkWriteResult Write(const std::uint8_t* data, std::size_t length) noexcept = 0;
    virtual bool Flush() noexcept = 0;
};

}  // namespace ovl::firmware
