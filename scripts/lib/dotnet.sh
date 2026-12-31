#!/usr/bin/env bash

# shellcheck source=context.sh
source "${BASH_SOURCE[0]%/*}/context.sh"

dotnet_build() {
  if ! is_windows; then
    "$DOTNET_EXE" build "$@"
    return
  fi

  # MSYS cannot reliably convert paths embedded in -p:Name=value. Pass
  # absolute Windows paths with forward slashes, including the project file.
  local project arg path
  local args=()
  project="$(cygpath -am "$1")"
  shift
  for arg in "$@"; do
    case "$arg" in
      -p:*Path=*|-p:AdofaiManaged=*|-p:AdofaiMods=*|-p:UnityModManagerDll=*|-p:AdofaiIpcBundle=*)
        path="$(cygpath -am "${arg#*=}")"
        if [[ "$arg" == -p:OutputPath=* ]]; then path="${path%/}/"; fi
        arg="${arg%%=*}=$path"
        ;;
    esac
    args+=("$arg")
  done
  MSYS2_ARG_CONV_EXCL='*' "$DOTNET_EXE" build "$project" "${args[@]}"
}
