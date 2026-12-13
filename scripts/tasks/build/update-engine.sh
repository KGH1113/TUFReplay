#!/usr/bin/env bash
set -euo pipefail

TASK_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../../lib/context.sh
source "$TASK_DIR/../../lib/context.sh"

configuration="${1:-Debug}"

DOTNET_ROOT="$DOTNET_ROOT" DOTNET_ROOT_ARM64="$DOTNET_ROOT_ARM64" \
  "$DOTNET_EXE" build "$TUFREPLAY_PROJECT_ROOT/src/TUFReplay.UpdateEngine/TUFReplay.UpdateEngine.csproj" \
    --configuration "$configuration" \
    -p:TUFReplayBuildFlavor="$TUFREPLAY_BUILD_FLAVOR" \
    -p:OutputPath="$TUFREPLAY_UPDATE_ENGINE_BUILD_OUTPUT/" \
    -p:AdofaiManaged="$ADOFAI_MANAGED" \
    -p:UnityModManagerDll="$UNITY_MOD_MANAGER_DLL"
