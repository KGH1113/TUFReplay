#!/usr/bin/env bash
set -euo pipefail

TASK_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../../lib/context.sh
source "$TASK_DIR/../../lib/context.sh"
# shellcheck source=../../lib/guards.sh
source "$TASK_DIR/../../lib/guards.sh"

artifact_path="${1:-$TUFREPLAY_LINUX_CAMERA_LIBRARY}"
require_file "$artifact_path"

objdump_tool=""
for candidate in llvm-objdump objdump; do
  if command -v "$candidate" >/dev/null 2>&1; then
    objdump_tool="$candidate"
    break
  fi
done
[ -n "$objdump_tool" ] || fail "Missing required command: llvm-objdump or objdump"

headers="$("$objdump_tool" -p "$artifact_path")"
symbols="$("$objdump_tool" -T "$artifact_path")"
# Here-strings, not pipes: grep -q exits at the first match, and under pipefail
# the writer's broken pipe would fail a valid artifact.
grep -Eq 'elf64-x86-64' <<<"$("$objdump_tool" -f "$artifact_path")" \
  || fail "libTUFReplayCamera.so is not an x86-64 ELF library."

required_exports=(
  tufreplay_camera_abi_version
  tufreplay_camera_create
  tufreplay_camera_last_create_error
  tufreplay_camera_wait_ready
  tufreplay_camera_get_state
  tufreplay_camera_get_diagnostics
  tufreplay_camera_stop
  tufreplay_camera_destroy
  tufreplay_camera_recording_prepare
  tufreplay_camera_recording_begin
  tufreplay_camera_recording_set_output
  tufreplay_camera_recording_get_stats
  tufreplay_camera_recording_seal
  tufreplay_camera_recording_finish
  tufreplay_camera_recording_cancel
  tufreplay_camera_recording_destroy
)
for symbol in "${required_exports[@]}"; do
  grep -Eq "[[:space:]]$symbol\$" <<<"$symbols" || fail "libTUFReplayCamera.so does not export $symbol."
done

# Only glibc: a C++ runtime of its own would not be on every distribution.
while IFS= read -r dependency; do
  case "$dependency" in
    libc.so.6 | libm.so.6 | libdl.so.2 | libpthread.so.0 | ld-linux-x86-64.so.2) ;;
    *) fail "libTUFReplayCamera.so depends on an unexpected library: $dependency" ;;
  esac
done < <(printf '%s\n' "$headers" | sed -n 's/^[[:space:]]*NEEDED[[:space:]]*//p')

# glibc 2.28 (Debian 10, Ubuntu 18.10) and later must load it.
while IFS= read -r version; do
  major="${version%%.*}"
  minor="${version#*.}"
  minor="${minor%%.*}"
  if [ "$major" -gt 2 ] || { [ "$major" -eq 2 ] && [ "$minor" -gt 28 ]; }; then
    fail "libTUFReplayCamera.so needs GLIBC_$version, newer than 2.28."
  fi
done < <(printf '%s\n' "$headers" | sed -n 's/.*GLIBC_\([0-9][0-9.]*\).*/\1/p' | sort -u)

printf 'Validated %s\n' "$artifact_path"
