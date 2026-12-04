// Real-desktop smoke test for the audio endpoint queries in TUFReplayNative.dll: reports
// whether the default recording endpoint is a Bluetooth device.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include <cstdio>

#include "tufreplay_win_native.h"

int wmain(int argc, wchar_t **argv) {
  const wchar_t *path = argc > 1 ? argv[1] : L"TUFReplayNative.dll";
  HMODULE module = LoadLibraryW(path);
  if (module == nullptr) {
    std::printf("FAIL load error=%lu\n", GetLastError());
    return 1;
  }
  using Transport = int32_t (*)(const uint16_t *);
  auto transport = reinterpret_cast<Transport>(
    reinterpret_cast<void *>(GetProcAddress(module, "tufreplay_win_audio_capture_transport")));
  if (transport == nullptr) {
    std::printf("FAIL export tufreplay_win_audio_capture_transport\n");
    return 1;
  }
  int32_t value = transport(nullptr);
  const char *name = value == TUFREPLAY_WIN_AUDIO_TRANSPORT_BLUETOOTH ? "bluetooth"
    : value == TUFREPLAY_WIN_AUDIO_TRANSPORT_OTHER                    ? "other"
                                                                       : "unknown";
  std::printf("PASS default capture transport=%s (%d)\n", name, value);
  return 0;
}
