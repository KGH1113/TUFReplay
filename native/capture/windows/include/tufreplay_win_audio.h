#ifndef TUFREPLAY_WIN_AUDIO_H
#define TUFREPLAY_WIN_AUDIO_H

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

typedef enum tufreplay_win_audio_transport {
  TUFREPLAY_WIN_AUDIO_TRANSPORT_UNKNOWN = 0,
  TUFREPLAY_WIN_AUDIO_TRANSPORT_OTHER = 1,
  TUFREPLAY_WIN_AUDIO_TRANSPORT_BLUETOOTH = 2,
} tufreplay_win_audio_transport;

// Audio capture endpoints. name is a UTF-16 endpoint friendly name as Unity lists
// it; a null name queries the default recording endpoint.
TUFREPLAY_WIN_EXPORT int32_t tufreplay_win_audio_capture_transport(const uint16_t *name);

#if defined(__cplusplus)
}
#endif

#endif
