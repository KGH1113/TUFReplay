#ifndef TUFREPLAY_EVENT_TAP_HPP
#define TUFREPLAY_EVENT_TAP_HPP

// The event tap's internals that tests/event_tap_tests.mm drives directly. Hidden,
// so the dylib still exports only the tufreplay_input_* C ABI.
#include <CoreGraphics/CoreGraphics.h>
#include <dispatch/dispatch.h>
#include <mach/mach_time.h>
#include <pthread.h>

#include <atomic>

#include "input_core.hpp"

#define TUFREPLAY_HIDDEN __attribute__((visibility("hidden")))

namespace tufreplay::input {
struct TUFREPLAY_HIDDEN InputContext {
  InputCore core;
  CFMachPortRef tap = nullptr; // Owned exclusively by the native RunLoop thread.
  pthread_t thread{};
  bool thread_created = false;
  std::atomic<bool> running{false}, stopping{false}, wake_pending{false};
  std::atomic<int32_t> last_error{TUFREPLAY_INPUT_ERROR_NONE}, last_system_error{0};
  dispatch_semaphore_t started = dispatch_semaphore_create(0);
  dispatch_semaphore_t events_available = dispatch_semaphore_create(0);
  mach_timebase_info_data_t timebase{};
};

TUFREPLAY_HIDDEN uint64_t clock_now_ns(const mach_timebase_info_data_t &timebase);

constexpr CGEventMask event_mask() {
  return CGEventMaskBit(kCGEventKeyDown) | CGEventMaskBit(kCGEventKeyUp)
    | CGEventMaskBit(kCGEventFlagsChanged)
    | CGEventMaskBit(kCGEventLeftMouseDown) | CGEventMaskBit(kCGEventLeftMouseUp)
    | CGEventMaskBit(kCGEventRightMouseDown) | CGEventMaskBit(kCGEventRightMouseUp)
    | CGEventMaskBit(kCGEventOtherMouseDown) | CGEventMaskBit(kCGEventOtherMouseUp);
}

TUFREPLAY_HIDDEN CGEventRef on_event(CGEventTapProxy proxy, CGEventType type, CGEventRef event, void *opaque);
} // namespace tufreplay::input

#endif
