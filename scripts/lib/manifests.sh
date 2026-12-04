#!/usr/bin/env bash

if [ "${TUFREPLAY_MANIFESTS_LOADED:-0}" = "1" ]; then
  return 0
fi
TUFREPLAY_MANIFESTS_LOADED=1

# Read by the scripts that source this file.
# shellcheck disable=SC2034
TUFREPLAY_RUNTIME_DLLS=(
  ElementUI.Core.dll
  ElementUI.UGUI.dll
  Microsoft.Data.Sqlite.dll
  SQLitePCLRaw.core.dll
  SQLitePCLRaw.provider.dynamic_cdecl.dll
  System.Buffers.dll
  System.Memory.dll
  System.Numerics.Vectors.dll
  System.Runtime.CompilerServices.Unsafe.dll
)
