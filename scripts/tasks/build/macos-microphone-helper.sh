#!/usr/bin/env bash
set -euo pipefail

TASK_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../../lib/context.sh
source "$TASK_DIR/../../lib/context.sh"
# shellcheck source=../../lib/guards.sh
source "$TASK_DIR/../../lib/guards.sh"

is_macos || fail "The macOS microphone helper can only be built on macOS."

require_command cargo
require_command lipo
require_command codesign
cd "$TUFREPLAY_PROJECT_ROOT/native/capture"
export MACOSX_DEPLOYMENT_TARGET=14.2
if command -v rustup >/dev/null 2>&1; then
  export PATH="$HOME/.cargo/bin:$PATH"
fi
cargo build --locked --release --target aarch64-apple-darwin --target x86_64-apple-darwin
if [ -e "$TUFREPLAY_MAC_HELPER_APP" ]; then
  safe_remove_tree "$TUFREPLAY_MAC_HELPER_APP" "$TUFREPLAY_MAC_HELPER_BUILD_OUTPUT"
fi
mkdir -p "$TUFREPLAY_MAC_HELPER_APP/Contents/MacOS"
cp packaging/macos/Info.plist "$TUFREPLAY_MAC_HELPER_APP/Contents/"
lipo -create target/{aarch64,x86_64}-apple-darwin/release/tuf-capture -output "$TUFREPLAY_MAC_HELPER_EXECUTABLE"
lipo "$TUFREPLAY_MAC_HELPER_EXECUTABLE" -verify_arch arm64
lipo "$TUFREPLAY_MAC_HELPER_EXECUTABLE" -verify_arch x86_64
codesign --force --sign - --timestamp=none "$TUFREPLAY_MAC_HELPER_APP"
codesign --verify --deep --strict "$TUFREPLAY_MAC_HELPER_APP"

printf '%s\n' "$TUFREPLAY_MAC_HELPER_APP"
