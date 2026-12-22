#!/usr/bin/env bash
set -euo pipefail

TASK_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../../lib/context.sh
source "$TASK_DIR/../../lib/context.sh"
# shellcheck source=../../lib/guards.sh
source "$TASK_DIR/../../lib/guards.sh"

# Runs the sign-in listener and the uploader on the Mono runtime inside ADOFAI, with the game's own
# class libraries, against a local stand-in for YouTube. The game is not started.
is_macos || fail "This test hosts the macOS game's runtime."
require_command clang
require_command csc
frameworks="$ADOFAI_MANAGED/../../../Frameworks"
require_file "$frameworks/libmonobdwgc-2.0.dylib"
require_file "$frameworks/libmono-native.dylib"
require_file "$TUFREPLAY_BUILD_OUTPUT/TUFReplay.dll"
test_temp_root="${TMPDIR:-/tmp}"
test_temp_root="${test_temp_root%/}"
test_dir="$(mktemp -d "$test_temp_root/tufreplay-youtube-mono.XXXXXX")"
trap 'safe_remove_tree "$test_dir" "$test_temp_root"' EXIT

clang -Wall -Werror -o "$test_dir/GameMonoHost" "$TUFREPLAY_PROJECT_ROOT/scripts/tests/GameMonoHost.c"
# The mod shows its internal types to an assembly of this name only.
csc -nologo -out:"$test_dir/TUFReplay.Tests.exe" \
  -r:"$TUFREPLAY_BUILD_OUTPUT/TUFReplay.dll" \
  -r:"$ADOFAI_MANAGED/netstandard.dll" \
  -r:"$ADOFAI_MANAGED/System.Net.Http.dll" \
  "$TUFREPLAY_PROJECT_ROOT/scripts/tests/YouTubeUploadMono.cs"
# The game tells its runtime about this library itself.
ln -s "$frameworks/libmono-native.dylib" "$test_dir/libmono-native.dylib"
printf '<configuration><dllmap dll="System.Native" target="%s"/></configuration>\n' \
  "$test_dir/libmono-native.dylib" >"$test_dir/mono.config"
MONO_CONFIG="$test_dir/mono.config" "$test_dir/GameMonoHost" "$frameworks/libmonobdwgc-2.0.dylib" \
  "$ADOFAI_MANAGED:$TUFREPLAY_BUILD_OUTPUT" "$test_dir/TUFReplay.Tests.exe" "$test_dir"
