#!/usr/bin/env bash
set -euo pipefail

TASK_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../../lib/context.sh
source "$TASK_DIR/../../lib/context.sh"
# shellcheck source=../../lib/guards.sh
source "$TASK_DIR/../../lib/guards.sh"

# Cross-compiles TUFReplayNative.dll for x86_64 Windows with zig, on macOS or Linux.
# One DLL holds three features' native code: the keyboard hook (native/input/windows),
# audio endpoint queries (native/capture/windows) and the camera relay
# (native/capture/camera-relay).
require_command zig

native_root="$TUFREPLAY_PROJECT_ROOT/native"
input_root="$native_root/input/windows"
audio_root="$native_root/capture/windows"
camera_root="$native_root/capture/camera-relay"
mkdir -p "$TUFREPLAY_WIN_NATIVE_BUILD_OUTPUT"

common_flags=(-std=c++17 -O2 -Wall -Wextra -Werror)
input_flags=(-I"$input_root/include" -I"$input_root/src")
audio_flags=(-I"$audio_root/include")
camera_flags=(-I"$camera_root/include" -I"$camera_root/src")

camera_sources=(
  "$camera_root/src/camera_relay.cpp"
  "$camera_root/src/capture_log.cpp"
  "$camera_root/src/matroska_writer.cpp"
  "$camera_root/src/platform.cpp"
  "$camera_root/src/preview.cpp"
)

# The event ring and camera relay core are platform independent; test them on
# the build host. The camera relay also builds as a host library that the C#
# tests drive with real pipes and FFmpeg.
zig c++ "${common_flags[@]}" "${input_flags[@]}" "$input_root/tests/event_ring_tests.cpp" \
  -o "$TUFREPLAY_WIN_NATIVE_BUILD_OUTPUT/event-ring-tests"
"$TUFREPLAY_WIN_NATIVE_BUILD_OUTPUT/event-ring-tests"
zig c++ "${common_flags[@]}" "${camera_flags[@]}" "$camera_root/tests/camera_core_tests.cpp" \
  "${camera_sources[@]}" -o "$TUFREPLAY_WIN_NATIVE_BUILD_OUTPUT/camera-core-tests"
"$TUFREPLAY_WIN_NATIVE_BUILD_OUTPUT/camera-core-tests"
zig c++ "${common_flags[@]}" "${camera_flags[@]}" -fvisibility=hidden -shared \
  "${camera_sources[@]}" -o "$TUFREPLAY_CAMERA_HOST_LIBRARY"

zig c++ -target x86_64-windows-gnu "${common_flags[@]}" "${input_flags[@]}" "${audio_flags[@]}" "${camera_flags[@]}" \
  -fno-exceptions -fno-rtti -shared \
  "$input_root/src/keyboard_hook.cpp" \
  "$audio_root/src/audio_endpoints.cpp" \
  "${camera_sources[@]}" \
  -luser32 -lole32 \
  -o "$TUFREPLAY_WIN_NATIVE_LIBRARY"

# Desktop smoke tests for a Windows machine; see native/README.md.
zig c++ -target x86_64-windows-gnu "${common_flags[@]}" "${input_flags[@]}" -municode \
  "$input_root/tests/keyboard_hook_smoke.cpp" \
  -luser32 \
  -o "$TUFREPLAY_WIN_INPUT_SMOKE"
zig c++ -target x86_64-windows-gnu "${common_flags[@]}" "${audio_flags[@]}" -municode \
  "$audio_root/tests/audio_endpoint_smoke.cpp" \
  -o "$TUFREPLAY_WIN_AUDIO_SMOKE"

rm -f "$TUFREPLAY_WIN_NATIVE_BUILD_OUTPUT"/*.pdb "$TUFREPLAY_WIN_NATIVE_BUILD_OUTPUT"/*.lib
printf '%s\n' "$TUFREPLAY_WIN_NATIVE_LIBRARY"
