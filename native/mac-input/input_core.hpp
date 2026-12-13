#ifndef TUFREPLAY_INPUT_CORE_HPP
#define TUFREPLAY_INPUT_CORE_HPP

#include "event_ring.hpp"
#include "tufreplay_input.h"
#include <array>
#include <atomic>
#include <cstddef>
#include <cstdint>

namespace tufreplay::input {
constexpr size_t kQueueCapacity = 8192;
constexpr uint64_t kMaxEventDelayNs = 1'000'000'000;
inline bool is_supported_key(uint32_t key) { return key < TUFREPLAY_INPUT_KEY_CAPACITY; }

class InputCore {
 public:
  bool apply(uint32_t key, bool down, uint64_t timestamp_ns, uint64_t flags) {
    callbacks_.fetch_add(1, std::memory_order_relaxed);
    if (!is_supported_key(key)) {
      unmapped_.fetch_add(1, std::memory_order_relaxed);
      return false;
    }
    const uint8_t next = down ? 1 : 0;
    if (state_[key].load(std::memory_order_relaxed) == next) {
      repeats_.fetch_add(1, std::memory_order_relaxed);
      return false;
    }
    state_[key].store(next, std::memory_order_release);
    tufreplay_input_event event{};
    event.timestamp_ns = timestamp_ns;
    event.modifier_flags = flags;
    event.key_code = key;
    event.down = next;
    if (!ring_.push(event)) return false;
    queued_.fetch_add(1, std::memory_order_relaxed);
    return true;
  }
  void synchronize(uint32_t key, bool down) {
    if (is_supported_key(key)) state_[key].store(down ? 1 : 0, std::memory_order_release);
  }
  bool down(uint32_t key) const {
    return is_supported_key(key) && state_[key].load(std::memory_order_acquire) != 0;
  }
  // Side-specific NX_DEVICE*KEYMASK bits carried by CGEventFlags. No query
  // back to WindowServer is required on the callback path.
  bool apply_modifier(uint32_t key, uint64_t flags, uint64_t timestamp_ns) {
    uint64_t mask = 0;
    switch (key) {
      case 0x3B: mask = 0x0001; break;
      case 0x38: mask = 0x0002; break;
      case 0x3C: mask = 0x0004; break;
      case 0x37: mask = 0x0008; break;
      case 0x36: mask = 0x0010; break;
      case 0x3A: mask = 0x0020; break;
      case 0x3D: mask = 0x0040; break;
      case 0x3E: mask = 0x2000; break;
      case 0x3F: mask = 1ull << 23; break; // Fn
      case 0x39: {
        // Caps Lock has a toggle event rather than a physical key-up stream.
        const bool pressed = apply(key, true, timestamp_ns, flags);
        return apply(key, false, timestamp_ns, flags) || pressed;
      }
      default: return false;
    }
    return apply(key, (flags & mask) != 0, timestamp_ns, flags);
  }
  void mark_fault(uint32_t fault) { faults_.fetch_or(fault, std::memory_order_relaxed); }
  // A late event marks the fault and is noted for the log: the first and the slowest since the
  // last take. The callback never waits; while a take is copying them, the event only counts.
  void observe_delay(uint64_t timestamp_ns, uint64_t now_ns, uint32_t event_type = 0, uint32_t code = 0) {
    if (now_ns <= timestamp_ns || now_ns - timestamp_ns <= kMaxEventDelayNs) return;
    mark_fault(TUFREPLAY_INPUT_FAULT_EVENT_DELAYED);
    if (late_lock_.test_and_set(std::memory_order_acquire)) {
      late_uncopied_.fetch_add(1, std::memory_order_relaxed);
      return;
    }
    const tufreplay_input_late_event event{timestamp_ns, now_ns - timestamp_ns, event_type, code};
    if (late_count_++ == 0) late_first_ = late_slowest_ = event;
    else if (event.delay_ns > late_slowest_.delay_ns) late_slowest_ = event;
    late_lock_.clear(std::memory_order_release);
  }
  void take_late_events(tufreplay_input_late_events *late) {
    // The callback holds the lock only for the few stores above.
    while (late_lock_.test_and_set(std::memory_order_acquire)) {}
    late->count = late_count_ + late_uncopied_.exchange(0, std::memory_order_relaxed);
    late->first = late_first_;
    late->slowest = late_slowest_;
    late_count_ = 0;
    late_first_ = late_slowest_ = tufreplay_input_late_event{};
    late_lock_.clear(std::memory_order_release);
  }
  uint32_t take_faults() { return faults_.exchange(0, std::memory_order_acq_rel); }
  int32_t drain(tufreplay_input_event *events, int32_t capacity) { return ring_.drain(events, capacity); }
  uint64_t take_dropped() { return ring_.take_dropped(); }
  void get_stats(tufreplay_input_stats *stats) const {
    if (stats == nullptr) return;
    stats->callback_count = callbacks_.load(std::memory_order_acquire);
    stats->queued_count = queued_.load(std::memory_order_acquire);
    stats->dropped_count = ring_.dropped();
    stats->repeat_count = repeats_.load(std::memory_order_acquire);
    stats->unmapped_count = unmapped_.load(std::memory_order_acquire);
    stats->device_count = 0; // Quartz merges devices.
    stats->queue_depth = ring_.depth();
  }
 private:
  std::array<std::atomic<uint8_t>, TUFREPLAY_INPUT_KEY_CAPACITY> state_{};
  native::EventRing<tufreplay_input_event, kQueueCapacity> ring_{};
  std::atomic<uint64_t> callbacks_{0}, queued_{0}, repeats_{0}, unmapped_{0};
  std::atomic<uint32_t> faults_{0};
  std::atomic_flag late_lock_ = ATOMIC_FLAG_INIT;
  std::atomic<uint64_t> late_uncopied_{0};
  uint64_t late_count_ = 0; // The rest is guarded by late_lock_.
  tufreplay_input_late_event late_first_{}, late_slowest_{};
};
} // namespace tufreplay::input
#endif
