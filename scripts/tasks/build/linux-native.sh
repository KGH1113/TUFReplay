#!/usr/bin/env bash
set -euo pipefail

TASK_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../../lib/context.sh
source "$TASK_DIR/../../lib/context.sh"
# shellcheck source=../../lib/guards.sh
source "$TASK_DIR/../../lib/guards.sh"
# shellcheck source=../../lib/camera-relay.sh
source "$TASK_DIR/../../lib/camera-relay.sh"

# Cross-compiles libTUFReplayCamera.so, the camera relay for x86_64 Linux, with zig on
# macOS or Linux. It targets glibc 2.28 and links libc++ statically, so it loads on any
# distribution ADOFAI runs on without a C++ runtime of its own. The relay's tests run in
# windows-native, on the build host.
require_command zig
mkdir -p "$TUFREPLAY_LINUX_NATIVE_BUILD_OUTPUT"

zig c++ -target x86_64-linux-gnu.2.28 -std=c++17 -O2 -Wall -Wextra -Werror \
  -fPIC -fvisibility=hidden -shared -I"$TUFREPLAY_CAMERA_RELAY_ROOT" \
  "${TUFREPLAY_CAMERA_RELAY_SOURCES[@]}" \
  -o "$TUFREPLAY_LINUX_CAMERA_LIBRARY"

printf '%s\n' "$TUFREPLAY_LINUX_CAMERA_LIBRARY"
