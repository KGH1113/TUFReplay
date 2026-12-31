#!/usr/bin/env bash

if [ "${TUFREPLAY_ARTIFACTS_LOADED:-0}" = "1" ]; then
  return 0
fi
TUFREPLAY_ARTIFACTS_LOADED=1

TUFREPLAY_ARTIFACTS_LIB_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=context.sh
source "$TUFREPLAY_ARTIFACTS_LIB_DIR/context.sh"
# shellcheck source=guards.sh
source "$TUFREPLAY_ARTIFACTS_LIB_DIR/guards.sh"
source "${BASH_SOURCE[0]%/*}/ipc-bundle.sh"
# shellcheck source=manifests.sh
source "$TUFREPLAY_ARTIFACTS_LIB_DIR/manifests.sh"
# shellcheck source=dependencies.sh
source "$TUFREPLAY_ARTIFACTS_LIB_DIR/dependencies.sh"
source "$TUFREPLAY_ARTIFACTS_LIB_DIR/build-metadata.sh"

copy_launcher_payload() {
  local destination="$1"
  local version launcher
  version="$(tufreplay_resolve_build_version "$TUFREPLAY_PROJECT_ROOT/src/TUFReplay/Info.json")"
  launcher="$destination/Runtime/launchers/$version"

  require_file "$TUFREPLAY_PROJECT_ROOT/src/TUFReplay/Info.json"
  require_file "$TUFREPLAY_PROJECT_ROOT/LICENSE"
  require_file "$TUFREPLAY_PROJECT_ROOT/THIRD_PARTY_NOTICES.md"
  require_file "$TUFREPLAY_BOOTSTRAP_BUILD_OUTPUT/TUFReplay.SdkLauncher.dll"

  # shellcheck disable=SC1090

  mkdir -p "$launcher"
  cp "$TUFREPLAY_PROJECT_ROOT/src/TUFReplay/Info.json" "$destination/"
  cp "$TUFREPLAY_PROJECT_ROOT/LICENSE" "$destination/"
  cp "$TUFREPLAY_PROJECT_ROOT/THIRD_PARTY_NOTICES.md" "$destination/"
  cp "$TUFREPLAY_BOOTSTRAP_BUILD_OUTPUT/TUFReplay.SdkLauncher.dll" "$launcher/"
  copy_ipc_bundle "$destination"
}

copy_runtime_core() {
  local destination="$1"

  require_file "$TUFREPLAY_PROJECT_ROOT/src/TUFReplay/Info.json"
  require_file "$TUFREPLAY_PROJECT_ROOT/LICENSE"
  require_file "$TUFREPLAY_PROJECT_ROOT/THIRD_PARTY_NOTICES.md"
  require_file "$TUFREPLAY_BUILD_OUTPUT/TUFReplay.dll"
  require_file "$TUFREPLAY_UPDATE_ENGINE_BUILD_OUTPUT/TUFReplay.UpdateEngine.dll"

  mkdir -p "$destination"
  cp "$TUFREPLAY_PROJECT_ROOT/src/TUFReplay/Info.json" "$destination/"
  cp "$TUFREPLAY_PROJECT_ROOT/LICENSE" "$destination/"
  cp "$TUFREPLAY_PROJECT_ROOT/THIRD_PARTY_NOTICES.md" "$destination/"
  cp "$TUFREPLAY_BUILD_OUTPUT/TUFReplay.dll" "$destination/"
  cp "$TUFREPLAY_UPDATE_ENGINE_BUILD_OUTPUT/TUFReplay.UpdateEngine.dll" "$destination/"
  cp "$TUFREPLAY_BOOTSTRAP_BUILD_OUTPUT/TUFReplay.SdkLauncher.dll" "$destination/"
  # Keep the actual deployed v1 controls for old updater validation and StageCandidate.
  verify_ipc_checksums "$TUFREPLAY_PROJECT_ROOT/vendor/adofai-ipc-legacy"
  cp "$TUFREPLAY_PROJECT_ROOT/vendor/adofai-ipc-legacy/"*.dll "$destination/"
  cp "$TUFREPLAY_PROJECT_ROOT/vendor/adofai-ipc-legacy/AdofaiIpcBootstrap.json" "$destination/"
  copy_ipc_bundle "$destination"
}

copy_runtime_dependencies() {
  local destination="$1"
  local requirement="${2:-required}"
  local dll

  for dll in "${TUFREPLAY_RUNTIME_DLLS[@]}"; do
    if [ "$requirement" = "required" ]; then
      require_file "$TUFREPLAY_BUILD_OUTPUT/$dll"
    fi
    if [ -f "$TUFREPLAY_BUILD_OUTPUT/$dll" ]; then
      cp "$TUFREPLAY_BUILD_OUTPUT/$dll" "$destination/"
    fi
  done
}

copy_assets() {
  local destination="$1"
  local requirement="${2:-required}"
  local source="$TUFREPLAY_PROJECT_ROOT/src/TUFReplay/Assets"
  local target="$destination/Assets"

  if [ "$requirement" = "required" ]; then
    require_dir "$source"
  elif [ ! -d "$source" ]; then
    return 0
  fi

  if [ -e "$target" ]; then
    safe_remove_tree "$target" "$destination"
  fi
  cp -R "$source" "$target"
}

copy_capture_binary() {
  local platform="$2" binary="tuf-capture"
  if [ "$platform" = windows ]; then binary="tuf-capture.exe"; fi
  local source="$TUFREPLAY_PROJECT_ROOT/build/capture/$platform/$binary"
  require_file "$source"
  mkdir -p "$1/Helpers/$platform"
  cp "$source" "$1/Helpers/$platform/$binary"
  if ! is_windows; then
    chmod +x "$1/Helpers/$platform/$binary"
  fi
}

copy_mac_helper() {
  local destination="$1"
  local requirement="${2:-required}"
  local helpers_root="$destination/Helpers"
  local target="$helpers_root/mac"

  if [ "$requirement" = "required" ]; then
    require_dir "$TUFREPLAY_MAC_HELPER_APP"
  elif [ ! -d "$TUFREPLAY_MAC_HELPER_APP" ]; then
    return 0
  fi

  mkdir -p "$helpers_root"
  if [ -e "$target" ]; then
    safe_remove_tree "$target" "$helpers_root"
  fi
  mkdir -p "$target"
  cp -R "$TUFREPLAY_MAC_HELPER_APP" "$target/"
}

copy_mac_native_input() {
  local destination="$1"
  local requirement="${2:-required}"

  if [ "$requirement" = "required" ]; then
    require_file "$TUFREPLAY_MAC_INPUT_LIBRARY"
  elif [ ! -f "$TUFREPLAY_MAC_INPUT_LIBRARY" ]; then
    return 0
  fi

  cp "$TUFREPLAY_MAC_INPUT_LIBRARY" "$destination/libTUFReplayInput.dylib"
}

copy_windows_native() {
  local destination="$1"
  local requirement="${2:-required}"

  if [ "$requirement" = "required" ]; then
    require_file "$TUFREPLAY_WIN_NATIVE_LIBRARY"
  elif [ ! -f "$TUFREPLAY_WIN_NATIVE_LIBRARY" ]; then
    return 0
  fi

  cp "$TUFREPLAY_WIN_NATIVE_LIBRARY" "$destination/TUFReplayNative.dll"
}

copy_linux_native() {
  local destination="$1"
  local requirement="${2:-required}"

  if [ "$requirement" = "required" ]; then
    require_file "$TUFREPLAY_LINUX_CAMERA_LIBRARY"
  elif [ ! -f "$TUFREPLAY_LINUX_CAMERA_LIBRARY" ]; then
    return 0
  fi

  cp "$TUFREPLAY_LINUX_CAMERA_LIBRARY" "$destination/libTUFReplayCamera.so"
}

copy_debug_symbols() {
  local destination="$1"

  if [ -f "$TUFREPLAY_BUILD_OUTPUT/TUFReplay.pdb" ]; then
    cp "$TUFREPLAY_BUILD_OUTPUT/TUFReplay.pdb" "$destination/"
  fi
}

copy_sqlite_override() {
  local destination="$1"
  local target

  if [ -z "${SQLITE_NATIVE_LIBRARY:-}" ]; then
    return 0
  fi

  require_file "$SQLITE_NATIVE_LIBRARY"
  target="$destination/$(basename "$SQLITE_NATIVE_LIBRARY")"
  cp "$SQLITE_NATIVE_LIBRARY" "$target"
  if is_windows; then return 0; fi
  chmod +x "$target" 2>/dev/null || true
  if command -v xattr >/dev/null 2>&1; then
    xattr -d com.apple.quarantine "$target" 2>/dev/null || true
    xattr -d com.apple.provenance "$target" 2>/dev/null || true
  fi
}

copy_windows_sqlite() {
  local destination="$1"
  local library

  library="$(windows_sqlite_library)"
  require_file "$library"
  cp "$library" "$destination/e_sqlite3.dll"
}
