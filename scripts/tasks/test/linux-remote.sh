#!/usr/bin/env bash
set -euo pipefail

TASK_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../../lib/context.sh
source "$TASK_DIR/../../lib/context.sh"
# shellcheck source=../../lib/guards.sh
source "$TASK_DIR/../../lib/guards.sh"

# Runs the Linux input tests (uinput -> evdev round trip, system SQLite) on a Linux machine
# over ssh. That machine needs a .NET 8+ runtime, the input group, and write access to
# /dev/uinput.
linux_host="${TUFREPLAY_LINUX_HOST:-}"
[ -n "$linux_host" ] || fail "Set TUFREPLAY_LINUX_HOST to the ssh host of a Linux test machine."
remote_dir="${TUFREPLAY_LINUX_TEST_DIR:-.cache/tufreplay-linux-tests}"
require_command ssh
require_command rsync
require_file "$TUFREPLAY_BUILD_OUTPUT/TUFReplay.dll"

test_temp_root="${TMPDIR:-/tmp}"
test_temp_root="${test_temp_root%/}"
output_dir="$(mktemp -d "$test_temp_root/tufreplay-linux-tests.XXXXXX")"
trap 'safe_remove_tree "$output_dir" "$test_temp_root"' EXIT

DOTNET_ROOT="$DOTNET_ROOT" DOTNET_ROOT_ARM64="$DOTNET_ROOT_ARM64" \
  "$DOTNET_EXE" build "$TUFREPLAY_PROJECT_ROOT/tests/TUFReplay.Tests/TUFReplay.Tests.csproj" \
    --nologo -v quiet -o "$output_dir" \
    -p:TUFReplayDll="$TUFREPLAY_BUILD_OUTPUT/TUFReplay.dll" \
    -p:AdofaiIpcBundle="$ADOFAI_IPC_BUNDLE" \
    -p:TUFReplayBootstrapDll="$TUFREPLAY_BOOTSTRAP_BUILD_OUTPUT/TUFReplay.SdkLauncher.dll" \
    -p:TUFReplayUpdateEngineDll="$TUFREPLAY_UPDATE_ENGINE_BUILD_OUTPUT/TUFReplay.UpdateEngine.dll" \
    -p:UnityModManagerDll="$UNITY_MOD_MANAGER_DLL" \
    -p:AdofaiManaged="$ADOFAI_MANAGED"

# The remote directory is quoted here on purpose, before ssh hands it to the remote shell.
quoted_remote_dir="$(printf '%q' "$remote_dir")"
printf 'Copying the tests to %s:%s\n' "$linux_host" "$remote_dir"
# shellcheck disable=SC2029
ssh "$linux_host" "mkdir -p $quoted_remote_dir"
rsync -a --delete "$output_dir/" "$linux_host:$remote_dir/"
# shellcheck disable=SC2029
ssh "$linux_host" "cd $quoted_remote_dir && dotnet TUFReplay.Tests.dll --linux"
