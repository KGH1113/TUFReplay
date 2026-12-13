// Test callback routing without installing a tap or posting input to macOS.
#include "event_tap.hpp"
#include <cstdlib>
#include <iostream>

using namespace tufreplay::input;

void require(bool condition, const char *message) {
  if (!condition) { std::cerr << "FAIL: " << message << '\n'; std::exit(1); }
}
int main() {
  require((event_mask() & CGEventMaskBit(kCGEventMouseMoved)) == 0, "mouse motion subscribed");
  require((event_mask() & CGEventMaskBit(kCGEventLeftMouseDragged)) == 0, "drag subscribed");
  require((event_mask() & CGEventMaskBit(kCGEventScrollWheel)) == 0, "scroll subscribed");
  InputContext context;
  mach_timebase_info(&context.timebase);
  CGEventRef keyboard = CGEventCreateKeyboardEvent(nullptr, 0, true);
  require(keyboard != nullptr, "offline key event creation failed");
  const uint64_t timestamp = clock_now_ns(context.timebase);
  CGEventSetTimestamp(keyboard, timestamp);
  require(on_event(nullptr, kCGEventKeyDown, keyboard, &context) == keyboard, "callback changed event");
  on_event(nullptr, kCGEventKeyDown, keyboard, &context);
  on_event(nullptr, kCGEventKeyUp, keyboard, &context);
  CFRelease(keyboard);
  CGEventRef mouse = CGEventCreateMouseEvent(nullptr, kCGEventOtherMouseDown, CGPointZero, static_cast<CGMouseButton>(4));
  require(mouse != nullptr, "offline mouse event creation failed");
  CGEventSetTimestamp(mouse, timestamp + 1);
  on_event(nullptr, kCGEventOtherMouseDown, mouse, &context);
  on_event(nullptr, kCGEventOtherMouseUp, mouse, &context);
  CFRelease(mouse);
  tufreplay_input_event events[8]{};
  require(context.core.drain(events, 8) == 4, "callback duplicated or lost input");
  require(events[0].timestamp_ns == timestamp, "Quartz timestamp was scaled twice");
  require(events[2].key_code == 132 && events[3].down == 0, "mouse button mapping changed");
  require(context.core.take_faults() == 0, "an event in time was marked late");
  CGEventRef late = CGEventCreateKeyboardEvent(nullptr, 49, true);
  require(late != nullptr, "offline late key event creation failed");
  CGEventSetTimestamp(late, clock_now_ns(context.timebase) - 2'000'000'000ull);
  on_event(nullptr, kCGEventKeyDown, late, &context);
  CFRelease(late);
  tufreplay_input_late_events lateEvents{};
  context.core.take_late_events(&lateEvents);
  require(lateEvents.count == 1 && lateEvents.slowest.event_type == kCGEventKeyDown && lateEvents.slowest.code == 49
    && lateEvents.slowest.delay_ns >= 2'000'000'000ull, "late key event was not noted");
  require(context.core.take_faults() == TUFREPLAY_INPUT_FAULT_EVENT_DELAYED, "late key event did not mark the fault");
  require(context.core.drain(events, 8) == 1, "late key event was not recorded");
  on_event(nullptr, kCGEventTapDisabledByTimeout, nullptr, &context);
  require(context.core.take_faults() == TUFREPLAY_INPUT_FAULT_TAP_TIMEOUT, "timeout reason lost");
  context.stopping.store(true);
  on_event(nullptr, kCGEventTapDisabledByUserInput, nullptr, &context);
  require(context.core.take_faults() == 0, "shutdown callback changed state");
  std::cout << "TUFReplay CGEvent offline callback tests passed.\n";
}
