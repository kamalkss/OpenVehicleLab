#pragma once

#include <array>
#include <atomic>
#include <cstddef>
#include <cstdint>

namespace ovl::firmware {

/// Wait-free, zero-heap, fixed-capacity Single-Producer Single-Consumer (SPSC) ring buffer.
/// Producer calls TryPush() from acquisition task; consumer calls TryPop() from transport task.
/// Overflows never block the producer and are counted atomically in DroppedCount().
template <typename T, std::size_t Capacity>
class SpscRingBuffer final {
    static_assert(Capacity >= 2U && (Capacity & (Capacity - 1U)) == 0U, "Capacity must be a power of two >= 2.");

public:
    bool TryPush(const T& item) noexcept {
        const std::size_t head = head_.load(std::memory_order_relaxed);
        const std::size_t tail = tail_.load(std::memory_order_acquire);
        const std::size_t used = head - tail;
        if (used >= Capacity) {
            dropped_count_.fetch_add(1ULL, std::memory_order_relaxed);
            return false;
        }

        buffer_[head & kMask] = item;
        head_.store(head + 1U, std::memory_order_release);

        const std::uint32_t new_used = static_cast<std::uint32_t>(used + 1U);
        const std::uint32_t current_hwm = high_watermark_.load(std::memory_order_relaxed);
        if (new_used > current_hwm) {
            high_watermark_.store(new_used, std::memory_order_relaxed);
        }
        return true;
    }

    bool TryPop(T& item_out) noexcept {
        const std::size_t tail = tail_.load(std::memory_order_relaxed);
        const std::size_t head = head_.load(std::memory_order_acquire);
        if (head == tail) {
            return false;
        }

        item_out = buffer_[tail & kMask];
        tail_.store(tail + 1U, std::memory_order_release);
        return true;
    }

    std::size_t CountApprox() const noexcept {
        const std::size_t head = head_.load(std::memory_order_acquire);
        const std::size_t tail = tail_.load(std::memory_order_acquire);
        return head - tail;
    }

    std::uint64_t DroppedCount() const noexcept {
        return dropped_count_.load(std::memory_order_acquire);
    }

    std::uint32_t HighWatermark() const noexcept {
        return high_watermark_.load(std::memory_order_acquire);
    }

    /// Resets queue indices and counters. Caller must ensure both producer and consumer are idle.
    void Reset() noexcept {
        head_.store(0U, std::memory_order_relaxed);
        tail_.store(0U, std::memory_order_relaxed);
        dropped_count_.store(0ULL, std::memory_order_relaxed);
        high_watermark_.store(0U, std::memory_order_relaxed);
    }

private:
    static constexpr std::size_t kMask = Capacity - 1U;

    std::array<T, Capacity> buffer_{};
    std::atomic<std::size_t> head_{0U};
    std::uint8_t pad_head_[64U - sizeof(std::atomic<std::size_t>)]{};
    std::atomic<std::size_t> tail_{0U};
    std::uint8_t pad_tail_[64U - sizeof(std::atomic<std::size_t>)]{};
    std::atomic<std::uint64_t> dropped_count_{0ULL};
    std::atomic<std::uint32_t> high_watermark_{0U};
};

}  // namespace ovl::firmware
