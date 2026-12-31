#!/usr/bin/env bash
# Run inside dbus-run-session. This session has its own PipeWire graph and state.
set -eu
tmp="$(mktemp -d)"
export XDG_RUNTIME_DIR="$tmp" HOME="$tmp" XDG_STATE_HOME="$tmp/state"
export PULSE_SERVER="unix:$tmp/pulse/native" ALSA_CONFIG_PATH="$tmp/alsa.conf"
unset PIPEWIRE_REMOTE
pids=()
cleanup() {
  for pid in "${pids[@]}"; do kill "$pid" 2>/dev/null || true; done
  wait || true
  rm -rf -- "$tmp"
}
trap cleanup EXIT
printf '%s\n' '</usr/share/alsa/alsa.conf>' 'pcm.!default { type pulse device "fixture.monitor" }' > "$ALSA_CONFIG_PATH"
pipewire > "$tmp/core.log" 2>&1 & pids+=("$!")
sleep .3
wireplumber > "$tmp/wire.log" 2>&1 & pids+=("$!")
pipewire-pulse > "$tmp/pulse.log" 2>&1 & pids+=("$!")
pulse_pid=$!
sleep 1
pactl load-module module-null-sink sink_name=fixture rate=48000 >/dev/null
sleep .5
ffmpeg -loglevel error -f lavfi -i sine=frequency=500:sample_rate=48000 -t 10 -f pulse -device fixture test > "$tmp/tone.log" 2>&1 & pids+=("$!")
if [ "${1:-}" = "--stall" ]; then
  export TUF_FIXTURE_PULSE_PID="$pulse_pid"
fi
python3 -u capture-devices.py target/release/tuf-capture --use-devices --audio-only
