#ifndef TUFREPLAY_INPUT_H
#define TUFREPLAY_INPUT_H

#include <stdbool.h>
#include <stdint.h>

#if defined(__cplusplus)
extern "C" {
#endif

#define TUFREPLAY_INPUT_ABI_VERSION 4u
#define TUFREPLAY_INPUT_KEY_CAPACITY 160u
#define TUFREPLAY_INPUT_MOUSE_BASE 128u

typedef enum tufreplay_input_access {
  TUFREPLAY_INPUT_ACCESS_GRANTED = 0,
  TUFREPLAY_INPUT_ACCESS_DENIED = 1,
  TUFREPLAY_INPUT_ACCESS_UNKNOWN = 2,
  TUFREPLAY_INPUT_ACCESS_UNAVAILABLE = 3,
} tufreplay_input_access;

typedef enum tufreplay_input_error {
  TUFREPLAY_INPUT_ERROR_NONE = 0,
  TUFREPLAY_INPUT_ERROR_PERMISSION = 1,
  TUFREPLAY_INPUT_ERROR_TAP_CREATE = 2,
  TUFREPLAY_INPUT_ERROR_RUN_LOOP_SOURCE = 3,
  TUFREPLAY_INPUT_ERROR_THREAD_START = 4,
  TUFREPLAY_INPUT_ERROR_START_TIMEOUT = 5,
} tufreplay_input_error;

typedef enum tufreplay_input_fault {
  TUFREPLAY_INPUT_FAULT_TAP_TIMEOUT = 1u,
  TUFREPLAY_INPUT_FAULT_TAP_DISABLED = 2u,
  TUFREPLAY_INPUT_FAULT_EVENT_DELAYED = 4u,
} tufreplay_input_fault;

typedef struct tufreplay_input_event {
  uint64_t timestamp_ns;
  uint64_t modifier_flags;
  uint32_t key_code;
  uint8_t down;
  uint8_t reserved[3];
} tufreplay_input_event;

typedef struct tufreplay_input_stats {
  uint64_t callback_count;
  uint64_t queued_count;
  uint64_t dropped_count;
  uint64_t repeat_count;
  uint64_t unmapped_count;
  uint32_t device_count;
  uint32_t queue_depth;
} tufreplay_input_stats;

// An event that reached the tap more than a second after it happened, which marks the
// capture TUFREPLAY_INPUT_FAULT_EVENT_DELAYED.
typedef struct tufreplay_input_late_event {
  uint64_t timestamp_ns; // When it happened, on the clock of tufreplay_input_clock_now_ns.
  uint64_t delay_ns;     // How long after that the tap received it.
  uint32_t event_type;   // Its CGEventType.
  uint32_t code;         // Its key code, or its mouse button.
} tufreplay_input_late_event;

// The late events since the last take: how many, the first and the slowest. A late event that
// arrives while a take is copying them is only counted.
typedef struct tufreplay_input_late_events {
  uint64_t count;
  tufreplay_input_late_event first;
  tufreplay_input_late_event slowest;
} tufreplay_input_late_events;

uint32_t tufreplay_input_abi_version(void);
int32_t tufreplay_input_check_access(void);
int32_t tufreplay_input_request_access(void);
uint64_t tufreplay_input_clock_now_ns(void);
void *tufreplay_input_create(void);
int32_t tufreplay_input_start(void *opaque_context);
void tufreplay_input_stop(void *opaque_context);
void tufreplay_input_destroy(void *opaque_context);
bool tufreplay_input_is_running(void *opaque_context);
int32_t tufreplay_input_last_error(void *opaque_context);
int32_t tufreplay_input_last_system_error(void *opaque_context);
int32_t tufreplay_input_wait_dequeue(void *opaque_context, tufreplay_input_event *events, int32_t capacity, int32_t timeout_ms);
int32_t tufreplay_input_copy_state(void *opaque_context, uint8_t *key_down, int32_t capacity);
uint64_t tufreplay_input_take_dropped(void *opaque_context);
uint32_t tufreplay_input_take_faults(void *opaque_context);
void tufreplay_input_get_stats(void *opaque_context, tufreplay_input_stats *stats);
void tufreplay_input_take_late_events(void *opaque_context, tufreplay_input_late_events *late);

#if defined(__cplusplus)
}
#endif

#endif
