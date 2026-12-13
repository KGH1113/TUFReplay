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
run_task "Build bootstrap (Debug)" "$TASKS_DIR/build/bootstrap.sh" Debug
run_task "Build update engine (Debug)" "$TASKS_DIR/build/update-engine.sh" Debug
run_task "Build mod (Debug)" "$TASKS_DIR/build/mod.sh" Debug
run_task "Build Linux native library" "$TASKS_DIR/build/linux-native.sh"
run_task "Run Linux input tests on ${TUFREPLAY_LINUX_HOST:-the Linux host}" "$TASKS_DIR/test/linux-remote.sh"
