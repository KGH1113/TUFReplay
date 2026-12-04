#!/usr/bin/env bash
set -euo pipefail

TASK_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../../lib/context.sh
source "$TASK_DIR/../../lib/context.sh"
# shellcheck source=../../lib/guards.sh
source "$TASK_DIR/../../lib/guards.sh"
# shellcheck source=../../lib/dependencies.sh
source "$TASK_DIR/../../lib/dependencies.sh"

sqlite_library="$(macos_test_sqlite_library)"
require_file "$sqlite_library"
require_file "$TUFREPLAY_BUILD_OUTPUT/TUFReplay.dll"
require_file "$TUFREPLAY_MAC_INPUT_LIBRARY"

# The Windows camera relay core, built for this host by the windows-native task.
camera_library=""
if [ -f "$TUFREPLAY_CAMERA_HOST_LIBRARY" ]; then
  camera_library="$TUFREPLAY_CAMERA_HOST_LIBRARY"
fi

TUFREPLAY_SQLITE_NATIVE_LIBRARY="$sqlite_library" \
TUFREPLAY_MAC_INPUT_LIBRARY="$TUFREPLAY_MAC_INPUT_LIBRARY" \
TUFREPLAY_CAMERA_NATIVE_LIBRARY="$camera_library" \
DOTNET_ROOT="$DOTNET_ROOT" DOTNET_ROOT_ARM64="$DOTNET_ROOT_ARM64" \
  "$DOTNET_EXE" run --project "$TUFREPLAY_PROJECT_ROOT/tests/TUFReplay.Tests/TUFReplay.Tests.csproj" \
    -p:TUFReplayDll="$TUFREPLAY_BUILD_OUTPUT/TUFReplay.dll" \
    -p:AdofaiIpcBundle="$ADOFAI_IPC_BUNDLE" \
    -p:TUFReplayBootstrapDll="$TUFREPLAY_BOOTSTRAP_BUILD_OUTPUT/TUFReplay.SdkLauncher.dll" \
    -p:TUFReplayUpdateEngineDll="$TUFREPLAY_UPDATE_ENGINE_BUILD_OUTPUT/TUFReplay.UpdateEngine.dll" \
    -p:UnityModManagerDll="$UNITY_MOD_MANAGER_DLL" \
    -p:AdofaiManaged="$ADOFAI_MANAGED"
