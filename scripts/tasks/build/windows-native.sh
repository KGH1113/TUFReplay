#!/usr/bin/env bash
set -euo pipefail

TASK_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../../lib/context.sh
source "$TASK_DIR/../../lib/context.sh"
# shellcheck source=../../lib/guards.sh
source "$TASK_DIR/../../lib/guards.sh"
# shellcheck source=../../lib/camera-relay.sh
source "$TASK_DIR/../../lib/camera-relay.sh"

# Builds TUFReplayNative.dll for x86_64 Windows with zig:
# the keyboard hook and audio endpoint query (native/windows) and the camera relay
# (native/camera-relay).
require_command zig

windows_root="$TUFREPLAY_PROJECT_ROOT/native/windows"
camera_root="$TUFREPLAY_CAMERA_RELAY_ROOT"
shared_root="$TUFREPLAY_PROJECT_ROOT/native/shared"
mkdir -p "$TUFREPLAY_WIN_NATIVE_BUILD_OUTPUT"

common_flags=(-std=c++17 -O2 -Wall -Wextra -Werror)

camera_sources=("${TUFREPLAY_CAMERA_RELAY_SOURCES[@]}")

# The host test suite uses POSIX pipes and a Unix shared library for C# tests.
if ! is_windows; then
  zig c++ "${common_flags[@]}" -I"$shared_root" "$shared_root/tests/event_ring_tests.cpp" \
    -o "$TUFREPLAY_WIN_NATIVE_BUILD_OUTPUT/event-ring-tests"
  "$TUFREPLAY_WIN_NATIVE_BUILD_OUTPUT/event-ring-tests"
  zig c++ "${common_flags[@]}" -I"$camera_root" "$camera_root/tests/camera_relay_tests.cpp" \
    "${camera_sources[@]}" -o "$TUFREPLAY_WIN_NATIVE_BUILD_OUTPUT/camera-core-tests"
  "$TUFREPLAY_WIN_NATIVE_BUILD_OUTPUT/camera-core-tests"
  zig c++ "${common_flags[@]}" -I"$camera_root" -fvisibility=hidden -shared \
    "${camera_sources[@]}" -o "$TUFREPLAY_CAMERA_HOST_LIBRARY"
fi

# Separate -I from its value so MSYS converts each path for native zig.
zig c++ -target x86_64-windows-gnu "${common_flags[@]}" -I "$windows_root" -I "$shared_root" -I "$camera_root" \
  -fno-exceptions -fno-rtti -shared \
  "$windows_root/keyboard_hook.cpp" \
  "$windows_root/audio_endpoints.cpp" \
  "${camera_sources[@]}" \
  -luser32 -lole32 \
  -o "$TUFREPLAY_WIN_NATIVE_LIBRARY"

# Desktop smoke tests for a Windows machine; see native/README.md.
zig c++ -target x86_64-windows-gnu "${common_flags[@]}" -I "$windows_root" -municode \
  "$windows_root/tests/keyboard_hook_smoke.cpp" \
  -luser32 \
  -o "$TUFREPLAY_WIN_INPUT_SMOKE"
zig c++ -target x86_64-windows-gnu "${common_flags[@]}" -I "$windows_root" -municode \
  "$windows_root/tests/audio_endpoint_smoke.cpp" \
  -o "$TUFREPLAY_WIN_AUDIO_SMOKE"

rm -f "$TUFREPLAY_WIN_NATIVE_BUILD_OUTPUT"/*.pdb "$TUFREPLAY_WIN_NATIVE_BUILD_OUTPUT"/*.lib
printf '%s\n' "$TUFREPLAY_WIN_NATIVE_LIBRARY"
