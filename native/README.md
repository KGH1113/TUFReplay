# Native code

Native libraries and the capture helper run outside the managed game loop. Linux keyboard input runs in C# through libc.

| Folder | Builds | Command |
| --- | --- | --- |
| `mac-input/` | `libTUFReplayInput.dylib`, the CGEvent tap that records keys and mouse buttons | `./scripts/run.sh mod-check` (macOS) |
| `capture/` | Rust audio and camera helper (CPAL, camera-rs, FFmpeg) | `./scripts/run.sh capture-build` |
| `windows/` | `TUFReplayNative.dll`: the keyboard hook and the audio endpoint query | `./scripts/run.sh windows-native` |
| `camera-relay/` | The camera relay, linked into `TUFReplayNative.dll`, built as `libTUFReplayCamera.so` for Linux (glibc 2.28, libc++ linked in), and as a host library for the C# tests | `./scripts/run.sh windows-native`, `./scripts/run.sh linux-native` |
| `shared/` | The single-producer event ring both input libraries queue events in | built with each |

## Capture builds

`capture/Cargo.toml` defines a Cargo workspace. Under `capture/crates/`, `capture-app` builds the executable, `capture-protocol` defines IPC, `capture-core` manages sessions and timing, and `capture-platform` isolates OS support. `capture-audio` and `capture-video` own their respective streams. macOS bundle resources live in `capture/packaging/macos/`.

Use Rust stable via rustup. Run `./scripts/run.sh capture-build` with FFmpeg on PATH on each host. Linux requires pkg-config and the ALSA development headers. Windows requires MSVC and the Windows SDK, with Bash for the script. The macOS build creates a signed universal app from the two Apple targets. The app retains the original helper bundle ID. Ad-hoc builds can require renewed camera and microphone consent.

Before running `./scripts/run.sh package`, collect `build/capture/windows/tuf-capture.exe` and `build/capture/linux/tuf-capture` from the same revision in those paths on the packaging host. The runtime starts separate instances of this binary for audio and video so a blocked camera cannot hold up microphone commands. The former Swift helper and camera relay are retained for comparison during device validation.

## TUFReplayNative.dll

- **Keyboard capture** (`windows/keyboard_hook.cpp`). A dedicated native thread installs the `WH_KEYBOARD_LL` hook at above-normal priority. The hook procedure stamps `QueryPerformanceCounter`, copies the raw `KBDLLHOOKSTRUCT` fields into a lock-free single-producer ring, and returns. It never calls managed code, takes a lock, or waits for the consumer. Every low-level hook in the system runs in one serialized chain shared with ADOFAI's async input (SkyHook). A managed hook procedure would be stopped by every Mono GC pause and could be silently removed by Windows after `LowLevelHooksTimeout`. A managed bridge thread in `WindowsNativeKeyboardEventSource` drains the ring, converts each stamp with `WindowsPerformanceCounterConverter`, and applies the same key normalization as the managed fallback hook. The stamp is raw QPC, not `Stopwatch` ticks: Unity's Mono counts `Stopwatch` from its first clock read, so an unconverted stamp lands ahead by the system uptime at game launch.
- **Audio endpoints** (`windows/audio_endpoints.cpp`). `tufreplay_win_audio_capture_transport` follows an endpoint's device topology to its adapter and reports Bluetooth (`BTHENUM`, `BTHHFENUM`, `BTHLE`) capture devices.
- **Camera relay** (`camera-relay/`). `tufreplay_camera.h` reads the FFmpeg DirectShow capture process's raw I420 output and `showinfo` timestamps on native threads, keeps a fixed frame pool, converts the live preview into the shared preview mapping, and streams each run's frames as Matroska into the encoder's input. A run's stream is prepared before the run and first sends a black warm-up frame, so the encoder opens its session while the level is open rather than at the first captured frame. The managed `FfmpegCameraSession` and `FfmpegCameraRecording` only manage processes and read counters, so camera frames add no Mono allocations or GC pauses to the game process. `tufreplay_camera.h` and `api.cpp` are the C ABI. `relay/` reads the capture process (`Relay`) and streams each run (`Recording`), `formats/` parses FFmpeg's log and writes Matroska, `frames/` holds the frame pool and the preview conversion, and `platform.*` wraps OS handles, threads and clocks.

`windows-native` cross-compiles the DLL for x86-64 Windows with zig on macOS or Linux, runs the platform-independent ring and camera relay tests on the build host, and validates exports and dependencies. The DLL only depends on system libraries and the Universal CRT. `mod-check` builds it when zig is installed; packaging requires it.

### Desktop smoke tests

The build also produces two programs. Run them in an interactive Windows session next to the DLL:

```bat
tufreplay-input-smoke.exe TUFReplayNative.dll
tufreplay-audio-smoke.exe TUFReplayNative.dll
```

The first installs the hook, injects 200 `F24` transitions with `SendInput`, and reports how long the hook took to receive them. The second reports the default recording endpoint's transport.
