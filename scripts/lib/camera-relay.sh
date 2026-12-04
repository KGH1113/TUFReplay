#!/usr/bin/env bash

if [ "${TUFREPLAY_CAMERA_RELAY_LOADED:-0}" = "1" ]; then
  return 0
fi
TUFREPLAY_CAMERA_RELAY_LOADED=1

# The camera relay (native/camera-relay) builds into TUFReplayNative.dll on Windows,
# libTUFReplayCamera.so on Linux, and a host library for the C# tests.
TUFREPLAY_CAMERA_RELAY_ROOT="$TUFREPLAY_PROJECT_ROOT/native/camera-relay"
# Read by the scripts that source this file.
# shellcheck disable=SC2034
TUFREPLAY_CAMERA_RELAY_SOURCES=(
  "$TUFREPLAY_CAMERA_RELAY_ROOT/api.cpp"
  "$TUFREPLAY_CAMERA_RELAY_ROOT/platform.cpp"
  "$TUFREPLAY_CAMERA_RELAY_ROOT/relay/relay.cpp"
  "$TUFREPLAY_CAMERA_RELAY_ROOT/relay/recording.cpp"
  "$TUFREPLAY_CAMERA_RELAY_ROOT/formats/capture_log.cpp"
  "$TUFREPLAY_CAMERA_RELAY_ROOT/formats/matroska_writer.cpp"
  "$TUFREPLAY_CAMERA_RELAY_ROOT/frames/preview.cpp"
)
