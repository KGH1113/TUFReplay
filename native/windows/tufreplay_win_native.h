#ifndef TUFREPLAY_WIN_NATIVE_H
#define TUFREPLAY_WIN_NATIVE_H

#include <stdint.h>

#ifndef TUFREPLAY_WIN_EXPORT
#if defined(_WIN32)
#define TUFREPLAY_WIN_EXPORT __declspec(dllexport)
#else
#define TUFREPLAY_WIN_EXPORT
#endif
#endif

#if defined(__cplusplus)
extern "C" {
#endif

// The ABI of the whole TUFReplayNative.dll, which also holds native/capture/windows
// (tufreplay_win_audio.h) and the camera relay (tufreplay_camera.h).
#define TUFREPLAY_WIN_NATIVE_ABI_VERSION 1u

typedef enum tufreplay_win_input_error {
  TUFREPLAY_WIN_INPUT_ERROR_NONE = 0,
  TUFREPLAY_WIN_INPUT_ERROR_HOOK_INSTALL = 1,
  TUFREPLAY_WIN_INPUT_ERROR_THREAD_START = 2,
  TUFREPLAY_WIN_INPUT_ERROR_START_TIMEOUT = 3,
} tufreplay_win_input_error;

// One WH_KEYBOARD_LL transition, exactly as the hook received it. Normalization
// stays in managed code so recordings keep their existing key semantics.
typedef struct tufreplay_win_key_event {
  int64_t qpc_ticks;    // Raw QueryPerformanceCounter at hook entry. Not Stopwatch ticks under Unity's Mono.
  uint32_t time_ms;     // KBDLLHOOKSTRUCT.time
  uint32_t virtual_key; // KBDLLHOOKSTRUCT.vkCode
  uint32_t scan_code;   // KBDLLHOOKSTRUCT.scanCode
  uint32_t flags;       // KBDLLHOOKSTRUCT.flags
  uint8_t down;
  uint8_t reserved[7];
} tufreplay_win_key_event;

typedef struct tufreplay_win_input_stats {
  uint64_t callback_count;
  uint64_t queued_count;
  uint64_t dropped_count;
  uint32_t queue_depth;
  uint32_t reserved;
} tufreplay_win_input_stats;

TUFREPLAY_WIN_EXPORT uint32_t tufreplay_win_native_abi_version(void);

// Keyboard capture. The hook procedure runs on a dedicated native thread, never
// calls managed code, never takes a lock and never waits for the consumer.
TUFREPLAY_WIN_EXPORT void *tufreplay_win_input_create(void);
TUFREPLAY_WIN_EXPORT int32_t tufreplay_win_input_start(void *context);
TUFREPLAY_WIN_EXPORT void tufreplay_win_input_stop(void *context);
TUFREPLAY_WIN_EXPORT void tufreplay_win_input_destroy(void *context);
TUFREPLAY_WIN_EXPORT int32_t tufreplay_win_input_is_running(void *context);
TUFREPLAY_WIN_EXPORT int32_t tufreplay_win_input_last_error(void *context);
TUFREPLAY_WIN_EXPORT int32_t tufreplay_win_input_last_system_error(void *context);
TUFREPLAY_WIN_EXPORT int32_t tufreplay_win_input_wait_dequeue(
  void *context, tufreplay_win_key_event *events, int32_t capacity, int32_t timeout_ms);
TUFREPLAY_WIN_EXPORT uint64_t tufreplay_win_input_take_dropped(void *context);
TUFREPLAY_WIN_EXPORT void tufreplay_win_input_get_stats(void *context, tufreplay_win_input_stats *stats);

#if defined(__cplusplus)
}
#endif

#endif
