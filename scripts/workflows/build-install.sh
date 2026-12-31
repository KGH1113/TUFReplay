#!/usr/bin/env bash
set -euo pipefail

WORKFLOW_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SCRIPTS_DIR="$(cd "$WORKFLOW_DIR/.." && pwd)"
TASKS_DIR="$SCRIPTS_DIR/tasks"
# shellcheck source=../lib/context.sh
source "$SCRIPTS_DIR/lib/context.sh"
# shellcheck source=../lib/logging.sh
source "$SCRIPTS_DIR/lib/logging.sh"

run_task "Validate local build inputs" "$TASKS_DIR/validate/local-build-inputs.sh"
run_task "Verify bundled IPC v2" "$TASKS_DIR/verify/adofai-ipc.sh"

if is_macos; then
  run_task "Build macOS microphone helper" "$TASKS_DIR/build/macos-microphone-helper.sh"
  run_task "Build macOS native input shim" "$TASKS_DIR/build/macos-native-input.sh"
  run_task "Validate macOS native input artifact" "$TASKS_DIR/validate/macos-native-input-artifact.sh"
else
  "$SCRIPTS_DIR/run.sh" capture-build
  log_skip "Build macOS native input shim (macOS only)"
fi

if command -v zig >/dev/null 2>&1; then
  run_task "Build Windows native library" "$TASKS_DIR/build/windows-native.sh"
  if is_windows && ! command -v llvm-objdump >/dev/null && ! command -v objdump >/dev/null; then
    log_skip "Validate Windows native library (install llvm-objdump or objdump)"
  else
    run_task "Validate Windows native library" "$TASKS_DIR/validate/windows-native-artifact.sh"
  fi
  if ! is_windows; then
    run_task "Build Linux native library" "$TASKS_DIR/build/linux-native.sh"
    run_task "Validate Linux native library" "$TASKS_DIR/validate/linux-native-artifact.sh"
  fi
else
  log_skip "Build Windows native library (install zig to build it)"
fi

run_task "Build bootstrap (Debug)" "$TASKS_DIR/build/bootstrap.sh" Debug
run_task "Build update engine (Debug)" "$TASKS_DIR/build/update-engine.sh" Debug
run_task "Build mod (Debug)" "$TASKS_DIR/build/mod.sh" Debug
run_task "Validate Unity/Mono compatibility" \
  "$TASKS_DIR/validate/unity-mono-compatibility.sh" \
  "$TUFREPLAY_BUILD_OUTPUT/TUFReplay.dll" \
  "$TUFREPLAY_BOOTSTRAP_BUILD_OUTPUT/TUFReplay.SdkLauncher.dll" \
  "$TUFREPLAY_UPDATE_ENGINE_BUILD_OUTPUT/TUFReplay.UpdateEngine.dll"

if is_macos; then
  run_task "Run C# tests" "$TASKS_DIR/test/csharp.sh"
else
  log_skip "Run C# tests (macOS native SQLite test setup only)"
fi

if [[ "${1:-}" == "--no-install" ]]; then
  log_skip "Install mod (verification only)"
else
  run_task "Install mod" "$TASKS_DIR/install/mod.sh"
fi
