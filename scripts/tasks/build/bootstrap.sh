#!/usr/bin/env bash
set -euo pipefail

TASK_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../../lib/dotnet.sh
source "$TASK_DIR/../../lib/dotnet.sh"

configuration="${1:-Debug}"

dotnet_build "$TUFREPLAY_PROJECT_ROOT/src/TUFReplay.Bootstrap/TUFReplay.Bootstrap.csproj" \
  --configuration "$configuration" \
  -p:OutputPath="$TUFREPLAY_BOOTSTRAP_BUILD_OUTPUT/" \
  -p:AdofaiManaged="$ADOFAI_MANAGED" \
  -p:UnityModManagerDll="$UNITY_MOD_MANAGER_DLL"
