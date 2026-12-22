#!/usr/bin/env bash
set -euo pipefail

TASK_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../../lib/context.sh
source "$TASK_DIR/../../lib/context.sh"
# shellcheck source=../../lib/logging.sh
source "$TASK_DIR/../../lib/logging.sh"

configuration="${1:-Debug}"

if [ -z "${TUFREPLAY_GOOGLE_CLIENT_SECRET:-}" ]; then
  log_skip "YouTube upload (set TUFREPLAY_GOOGLE_CLIENT_SECRET in .env to include it)"
fi

DOTNET_ROOT="$DOTNET_ROOT" DOTNET_ROOT_ARM64="$DOTNET_ROOT_ARM64" \
  "$DOTNET_EXE" build "$TUFREPLAY_PROJECT_ROOT/src/TUFReplay/TUFReplay.csproj" \
    --configuration "$configuration" \
    -p:TUFReplayBuildFlavor="$TUFREPLAY_BUILD_FLAVOR" \
    -p:OutputPath="$TUFREPLAY_BUILD_OUTPUT/" \
    -p:AdofaiManaged="$ADOFAI_MANAGED" \
    -p:AdofaiMods="$ADOFAI_MODS_DIR" \
    -p:UnityModManagerDll="$UNITY_MOD_MANAGER_DLL" \
    -p:AdofaiIpcBundle="$ADOFAI_IPC_BUNDLE"
