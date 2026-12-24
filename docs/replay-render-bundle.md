# Replay rendering integration

The companion's Render action starts a render job in TUFReplay. TUFReplay prepares a
recording bundle, then hands the job to the installed OrbitRender mod, which reports
progress and cancellation back. OrbitRender must be installed and enabled separately. Its
current settings determine the output format and local output folder. Camera and
microphone inclusion are chosen in the dialog. TUFReplay snapshots their calibration and
microphone gain when the bundle is prepared.

## Who does what

With OrbitRender's RenderApi 3, TUFReplay leads the render and OrbitRender only renders:

- **TUFReplay** replays the recording as OrbitRender's host (`RenderReplayHost`):
  - it applies the recorded settings, inputs and hits, clear, death and end
  - it hands mods the replay through `ReplayApi`: clock, keys, the canvases to capture, and capture calls. See [replay-api](replay-api/README.md).
  - it draws the recorded webcam on a canvas OrbitRender captures with the HUD, decoding it with the shared FFmpeg, so the picture is encoded only once. The request then leaves `media.webcam` out. Without FFmpeg it stays in, and OrbitRender composes it as before.
- **OrbitRender** opens the level and runs the offline clock and frame loop. It captures frames and audio, encodes them, composes the microphone (and a webcam left in the request), and writes the file.

TUFReplay calls `RenderApi.StartHostedReplay(requestJson, host)`. The request carries only:
- the level path and file hash
- the start tile
- the recorded input offset and clear time
- the media with absolute paths
- the render options

OrbitRender does not read the bundle. The bundle below is TUFReplay's own format: the host reads it back.

**Older OrbitRender (RenderApi 2)**: TUFReplay still hands it the bundle's `manifest.json` through `StartReplay`, and OrbitRender replays the recording itself, as before.

## Export lifecycle

`replay.render-bundle.export` takes `{runId, levelPath?, includeWebcam?, includeMicrophone?}`.
Both inclusion flags default to true. It returns a quick job status with `jobId`, `runId`,
`state`, `progress`, `manifestPath`, `errorCode`, `errorMessage`, and optional
`errorDetails: {field, line, file}`.
`replay.render-bundle.status.get` and `replay.render-bundle.cancel` take `{jobId}`.
States are `preparing`, `completed`, `failed`, or `cancelled`.

Settings are snapshotted on the game thread. Database access, CSV normalization, hashing,
and streamed media copies run on a worker. Level decode and gameplay hash validation use
the existing game-thread validator. A file SHA-256 checked before and after validation is
included so the consumer can reject a level that changes after export. Level assets remain
at their original paths; a bundle is local to this installation, not a portable level archive.

The exporter accepts current replay-engine recordings with explicit origin, terminal,
pitch, calibration, and judgment data. It rejects keys from an unsupported keyboard platform,
missing accepted hit judgments, nonfinite values, events beyond the terminal time, and
out-of-order timelines. It never guesses a missing calibration. A key that no Unity `KeyCode`
names, such as a volume, media or IME-only key, is left out of `inputs.csv`: no key viewer can
show it, and judgments come from `hits.csv`. Legacy records may remain playable by other paths
while being unavailable to this export contract.

Bundles are written below the mod's `RenderBundles/<jobId>` directory. Only one preparation
job runs at once. A webcam storage lease pins the original MP4 until the owned copy finishes;
microphone WAV data is streamed from its repository. Completed owned copies survive normal
camera or microphone retention. Cancellation and failure remove partial bundles. Older
bundles and finished in-memory job records expire after 24 hours when another export starts.
Mod shutdown cancels unfinished work. Export does not delete or change the original recordings.

## Files

`manifest.json` contains `schemaVersion: 1`, `recordingId`, `level`, `replay`, `inputsFile`,
`hitsFile`, and `media`. The level object includes its absolute `path`, `fileSha256`,
`gameplayHash`, and `gameplayHashVersion`. The hash is version 5 when the run has one, which
ignores effects, song volume and file name, so a VFX and a plain copy of a chart share it;
runs recorded before version 5 that were never checked against their file again keep
version 4. Replay metadata includes
`gameplayStartSongPosition`, `effectivePitch`, `gameInputOffsetMs`, `noFailMode`,
`judgmentSystem`, `judgmentDifficulty`, optional `hitMarginLimit`, `startTile`, `result`,
`wonTimeUs`, and `terminalTimeUs`. Optional `speedMultiplier` is the speed on top of the
level's pitch (the editor's Ctrl+Space speed, a speed trial or practice mode) and is already
part of `effectivePitch`. The host shows it after the level name the way the game does;
bundles without it played at 1x. New recordings capture ADOFAI's gameplay hit limit
(`None`, `PerfectsOnly`, or `PurePerfectOnly`) when gameplay starts. The hosted replay keeps
that limit for the whole render, like an in-game replay: a press it refused is in `hits.csv`
and leaves the planet on its tile. Older recordings omit the setting and render with `None`;
consumers must preserve their legacy behavior when it is absent.
Version 1 exports runs from tile 0 and recorded mid-level/checkpoint starts. The renderer
restores the native checkpoint state and music position. Negative start tiles are invalid;
the renderer also checks that the tile exists in the loaded level. `result` preserves
`cleared`, `failed` or `aborted` so failed runs without an accepted final hit still show death.
New failed runs add `failedTimeUs`, the death, and keep recording keys on the fail screen up to
`terminalTimeUs`. After `wonTimeUs` or `failedTimeUs`, recording time follows real time instead of
the song. Older failed runs omit `failedTimeUs` and die at `terminalTimeUs`.
All event times are signed integer microseconds in the recorded replay timeline. Inputs
during countdown may be negative; export preserves those times and their stable sequence
instead of clamping or rejecting them. Negative time alone does not imply missing timing
or judgment data. The renderer maps countdown events before gameplay begins, establishes
the definitive gameplay anchor at player control, and keeps the post-clear input tail.
The web dialog's **Extra wait after recording** setting adds 0–30 output seconds after
terminal. On failure it waits for the native death animation to finish first, including
the explosion with a zero delay. This is independent of the recording's pitch.
The **Clear screen time limit** caps the total time after the recorded win, including
that extra wait. The companion defaults to 5 seconds and offers 0–30 seconds or Unlimited.
Omitting `clearScreenLimitSeconds` in a render request preserves the full tail.

Renderer job status may include `waitingForGameFocus` (older servers omit it, treated as
false). While automatic ImplDmNote placement cannot read the game window, the web shows
the reason and asks the user to restore and click ADOFAI. This preparation wait remains
cancellable and expires after 30 seconds. Missing focus and bounds still unreadable after
focus have separate timeout errors; manual placement and other capture errors are unchanged.

`inputs.csv` has the exact header:

```csv
timeUs,key,down,sequence
```

Keys are symbolic Unity `KeyCode` names resolved from the recording's native platform,
including aliases such as `Return`, `LeftArrow`, `BackQuote`, `Period`, and `KeypadEnter`.
Korean Windows layouts record Right Alt and Right Ctrl as the Hangul (`0x15`) and Hanja
(`0x19`) IME keys; their scan codes name the physical keys, so they export as `RightAlt` and
`RightControl`. Keypad 5 with Num Lock off (`VK_CLEAR`) exports as `Keypad5`, and the
Application key as `Menu`.
`down` is 0 or 1. A monotonically increasing sequence preserves press/release ordering,
including short pulses with the same timestamp. Conversion never emits OS keyboard events.

The optional `heldInputSequences` array in `manifest.json` lists sequence numbers for keys
already held when capture started or resumed. A key viewer can show those keys as held
without adding a press. Older bundles omit the array and treat every down as a press.

`hits.csv` has the exact header:

```csv
timeUs,floorId,angle,overloadCounter,noFailHit,isAuto,nextFloorAuto,cachedAngle,targetExitAngle,midspinInfiniteMargin,rdcAuto,freeRoamSection,margin
```

Hit geometry, overload state, flags, free-roam section, and resolved `HitMargin` enum name
are preserved. Equal-time hits retain their stored order. Numeric CSV data uses invariant culture.

The hosted replay follows the same hit sequence as the in-game replay. On the matching
`floorId` and `freeRoamSection`, it waits for the planet to reach `angle` (the signed
difference from the target exit angle in radians, adjusted for rotation direction).
It checks the new planet after every hit. Several hits can share a recorded `timeUs`
when a frame stalls and still play on separate frames. At the end of gameplay, the host
can finish the last accepted hit on its matching tile and section before leaving player
control. Keys and mod events continue to follow their recorded times.

## Media coordinates and timing

When present, `media.webcam` has an owned relative `path`, source `width` and `height`,
`durationUs`, `captureStartOffsetUs`, `gameplayRate`, piecewise `timeline` segments,
`offsetMs`, `mirror`, `crop`, and `layout`. Segments contain `timelineTimeUs`, `videoTimeUs`,
and `gameplayRate`; they preserve the original pause/speed/clear mapping.

Crop uses normalized source-image edges `{left, top, right, bottom}` with top-left origin.
Mirroring follows crop. Layout uses `{left, top, width, height}` normalized against the
game's screen dimensions at export. Positions outside 0..1 are valid because users can
place the camera partly off-screen. The snapshot preserves the displayed crop aspect ratio.

When present, `media.microphone` contains the owned relative `path`, `sampleRate`, `channels`,
`frameCount`, `captureStartOffsetUs`, `latencyUs`, and `volume`. Positive `latencyUs` moves
the microphone earlier: the corrected start is `captureStartOffsetUs - latencyUs`.
`volume` is linear amplitude gain converted from the saved -20..+30 dB setting, so it may
exceed 1 (up to approximately 31.622). The consumer must apply its limiter when amplifying.
Missing recordings are omitted even when the inclusion checkbox is enabled.

## Validation boundary

Missing metadata fields, malformed CSV values, an unsupported keyboard platform or judgment,
out-of-order events, and events beyond terminal time have distinct error codes. The web shows localized
recovery guidance and the affected field or row when available. CSV export validation counts
the neutral header as line one; errors encountered while reading native replay payloads
refer to their original payload row.

The neutral CSV contract, signed countdown events, input normalization, precise invalid
data rejection, cancellation checks, namespace routing, output option validation, and
retained download URL validation have automated
tests. Unity/Mono build checks do not prove an installed game's frame timing or each overlay
mod's runtime compatibility. Pixel capture and replay input support are distinct capabilities;
the separate renderer reports unsupported or unverified mod behavior as warnings.
Offline Unity frame capture (`Time.captureFramerate > 0`) suppresses new TUFReplay recordings.
