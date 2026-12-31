#!/usr/bin/env bash
set -euo pipefail

SCRIPTS_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=lib/logging.sh
source "$SCRIPTS_DIR/lib/logging.sh"

usage() {
  cat <<'USAGE'
Usage: ./scripts/run.sh <command>

Commands:
  build       Build, test, and install the mod
  mod-check   Build and test the mod without installing it
  renderer-test Test the installer against the latest OrbitRender release
  ffmpeg-mono-test Verify the built FFmpeg installer lock in standalone Mono
  linux-test  Build and run the Linux input tests over ssh (set TUFREPLAY_LINUX_HOST)
  mod-format  Format changed C# files (use 'mod-format check' to verify)
  camera-copy-bench  Compare camera frame copy paths in standalone Mono
  package     Build the release package and metadata
  web-test    Run web unit and contract tests (optional test filters)
  web-format  Format the companion web source
  web-lock    Refresh the local web dependency lockfile
  ipc-generate Generate the typed C# and TS IPC contract
  ipc-check   Verify generated IPC code and the pinned npm SDK
  ipc-test    Test the generated contract against the bundled IPC runtime
  migration-check Test the release ZIP with the actually published beta.4 updater
  web-check   Run web tests, typecheck, Biome, and production build
  web-dev     Run the companion web development server (extra arguments go to Vite)
  capture-build Build and test the native Rust capture helper for this host
  mac-helper  Build and verify the macOS microphone/webcam helper
  windows-native Cross-compile and validate the Windows native library (needs zig)
  linux-native  Cross-compile and validate the Linux camera library (needs zig)
  source-format Format C# source with the repository tool
  source-check  Check C# source formatting
  check       Validate all shell scripts
  help        Show this help
USAGE
}

command_name="${1:-help}"
case "$command_name" in
  build)
    exec "$SCRIPTS_DIR/workflows/build-install.sh"
    ;;
  mod-check)
    exec "$SCRIPTS_DIR/workflows/build-install.sh" --no-install
    ;;
  renderer-test)
    exec bash "$SCRIPTS_DIR/tasks/test/renderer.sh"
    ;;
  ffmpeg-mono-test)
    exec bash "$SCRIPTS_DIR/tasks/test/ffmpeg-mono.sh"
    ;;
  linux-test)
    exec "$SCRIPTS_DIR/workflows/linux-test.sh"
    ;;
  mod-format)
    shift
    exec bash "$SCRIPTS_DIR/tasks/dev/mod-format.sh" "$@"
    ;;
  camera-copy-bench)
    shift
    exec bash "$SCRIPTS_DIR/tasks/dev/camera-copy-bench.sh" "$@"
    ;;
  package)
    exec "$SCRIPTS_DIR/workflows/package-release.sh"
    ;;
  web-test)
    exec bun run --cwd "$SCRIPTS_DIR/../web" test "${@:2}"
    ;;
  web-format)
    exec bun run --cwd "$SCRIPTS_DIR/../web" format
    ;;
  web-lock)
    exec bun install --cwd "$SCRIPTS_DIR/../web" --lockfile-only
    ;;
  ipc-check)
    bash "$SCRIPTS_DIR/tasks/verify/ipc-generated.sh" --check
    exec bun run --cwd "$SCRIPTS_DIR/../web" ipc:check
    ;;
  ipc-generate)
    shift
    exec bash "$SCRIPTS_DIR/tasks/verify/ipc-generated.sh" "$@"
    ;;
  ipc-test)
    exec bash "$SCRIPTS_DIR/tasks/verify/ipc-runtime.sh"
    ;;
  migration-check)
    exec bash "$SCRIPTS_DIR/tasks/verify/sdk-migration.sh"
    ;;
  web-check)
    run_task "Verify companion web workspace" "$SCRIPTS_DIR/tasks/verify/web.sh"
    ;;
  web-dev)
    shift
    exec bash "$SCRIPTS_DIR/tasks/dev/web.sh" "$@"
    ;;
  windows-native)
    run_task "Build Windows native library" "$SCRIPTS_DIR/tasks/build/windows-native.sh"
    run_task "Validate Windows native library" "$SCRIPTS_DIR/tasks/validate/windows-native-artifact.sh"
    ;;
  linux-native)
    run_task "Build Linux native library" "$SCRIPTS_DIR/tasks/build/linux-native.sh"
    run_task "Validate Linux native library" "$SCRIPTS_DIR/tasks/validate/linux-native-artifact.sh"
    ;;
  capture-build)
    cd "$SCRIPTS_DIR/../native/capture"
    cargo test --locked --release
    case "$(uname -s)" in
      Darwin) exec "$SCRIPTS_DIR/tasks/build/macos-microphone-helper.sh" ;;
      Linux) platform=linux; binary=tuf-capture ;;
      *) platform=windows; binary=tuf-capture.exe ;;
    esac
    cargo build --locked --release
    mkdir -p "../../build/capture/$platform"
    cp "target/release/$binary" "../../build/capture/$platform/"
    ;;
  mac-helper)
    run_task "Build macOS microphone helper" "$SCRIPTS_DIR/tasks/build/macos-microphone-helper.sh"
    ;;
  source-format|source-check)
    source "$SCRIPTS_DIR/lib/context.sh"
    format_action="format"
    if [[ "$command_name" == "source-check" ]]; then format_action="check"; fi
    exec "$DOTNET_EXE" csharpier "$format_action" "$TUFREPLAY_PROJECT_ROOT/src/TUFReplay" "$TUFREPLAY_PROJECT_ROOT/tests/TUFReplay.Tests"
    ;;
  check)
    exec "$SCRIPTS_DIR/workflows/check-scripts.sh"
    ;;
  help|-h|--help)
    usage
    ;;
  *)
    printf 'Unknown command: %s\n\n' "$command_name" >&2
    usage >&2
    exit 2
    ;;
esac
