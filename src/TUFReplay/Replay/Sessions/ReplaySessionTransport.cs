using System;
using System.Collections.Generic;
using TUFReplay.Activity.Models;
using TUFReplay.ModApi.Playback;
using TUFReplay.Replay.Models;
using TUFReplay.Replay.Playback;
using TUFReplay.Replay.Preparation;
using TUFReplay.Replay.Seeking;
using TUFReplay.Replay.Seeking.Timeline;
using TUFReplay.Replay.Timeline;
using TUFReplay.Replay.Transport;
using TUFReplay.Shared.Compatibility;
using UnityEngine;

namespace TUFReplay.Replay.Sessions;

public static partial class ReplaySessionService
{
  public static bool TryGetPlaybackSnapshot(out long replayTimeUs, out double timelineRate)
  {
    timelineRate = CurrentTimelineRate();
    return TryComputeReplayTimeUs(out replayTimeUs, out _);
  }

  internal static bool TryGetTimelineSnapshot(out ReplayTimelinePlaybackSnapshot snapshot)
  {
    snapshot = default;
    ActiveReplayContext context = _activeContext;
    if (context == null || !ReplayPlaybackCoordinator.IsTimelinePlaying)
      return false;
    if (!TryGetControllerState(out States state))
      return false;
    bool atRunEnd = IsAtRunEnd(context, state);
    if (!atRunEnd && !CanDisplayTimeline(state))
      return false;
    if (!TryComputeTimelineTimeUs(out long elapsedTimeUs))
      return false;
    // A move past the run's end shows its position while the run's last moment plays.
    if (HasRunEndTarget)
      elapsedTimeUs = _runEndTargetUs;

    long durationTimeUs = TimelineDurationTimeUs(context);
    elapsedTimeUs = Math.Max(0L, Math.Min(elapsedTimeUs, durationTimeUs));
    // The run's last moment before a move past its end plays on by itself.
    bool canTogglePause =
      !_timelineRestartPending
      && !HasRunEndTarget
      && (atRunEnd || state == States.Countdown || state == States.Checkpoint || state == States.PlayerControl);
    bool canSeek = (atRunEnd || state == States.PlayerControl) && durationTimeUs > 0L && !_timelineRestartPending;
    snapshot = new ReplayTimelinePlaybackSnapshot(
      context.RunId,
      elapsedTimeUs,
      durationTimeUs,
      Math.Min(TimelineRunEndTimeUs(context), durationTimeUs),
      ADOBase.controller != null && ADOBase.controller.paused,
      canTogglePause,
      canSeek
    );
    return true;
  }

  internal static bool TryGetTimelineJudgments(out ReplayTimelineJudgmentSnapshot[] judgments)
  {
    judgments = Array.Empty<ReplayTimelineJudgmentSnapshot>();
    ActiveReplayContext context = _activeContext;
    List<ReplayHitContext> hitContexts = context?.HitContexts;
    if (context == null || hitContexts == null)
      return false;
    if (hitContexts.Count == 0)
      return true;

    long durationTimeUs = TimelineDurationTimeUs(context);
    RunJudgmentSystem judgmentSystem = AdofaiRuntimeCompatibility.ParseJudgmentSystem(context.Meta?.judgmentSystem);
    List<ReplayTimelineJudgmentSnapshot> resolved = new List<ReplayTimelineJudgmentSnapshot>(hitContexts.Count);
    for (int i = 0; i < hitContexts.Count; i++)
    {
      ReplayHitContext hitContext = hitContexts[i];
      HitMargin hitMargin = ReplayHitContextPlayer.ResolveHitMargin(ADOBase.controller, hitContext);
      if (!ReplayTimelineJudgmentMath.TryMapHitMargin(hitMargin, judgmentSystem, out ReplayTimelineJudgmentKind kind))
        continue;

      long timeUs = Math.Max(0L, Math.Min(hitContext.TimeUs, durationTimeUs));

      resolved.Add(new ReplayTimelineJudgmentSnapshot(timeUs, kind));
    }

    judgments = resolved.ToArray();
    return true;
  }

  internal static void TryTogglePauseFromTimeline()
  {
    if (!TryGetTimelineSnapshot(out ReplayTimelinePlaybackSnapshot snapshot) || !snapshot.CanTogglePause)
      return;
    if (_timelineScrubActive || _timelineRestartPending)
      return;

    if (!TryComputeTimelineTimeUs(out long replayTimeUs))
      return;

    TrySetTimelinePaused(!snapshot.Paused, replayTimeUs);
  }

  // Past the run's end the replay is on the real clock, and the fail screen is no playback state
  // for the checks of the song clock.
  private static bool TryComputeTimelineTimeUs(out long nowUs)
  {
    ActiveReplayContext context = _activeContext;
    if (context != null && context.RealTimeClockStarted)
      return ReplayClock.TryComputeReplayTimeUs(context, out nowUs, out _);
    return TryComputeReplayTimeUs(out nowUs, out _);
  }

  internal static void TrySeekTimelineRelative(int deltaSeconds)
  {
    if (_timelineScrubActive || _timelineRestartPending || deltaSeconds == 0)
      return;
    if (!TryGetTimelineSnapshot(out ReplayTimelinePlaybackSnapshot snapshot) || !snapshot.CanSeek)
      return;

    long deltaUs = (long)deltaSeconds * 1_000_000L;
    long targetTimeUs = ClampTimelineSeekTime(snapshot.ElapsedTimeUs + deltaUs, snapshot.DurationTimeUs);
    if (!BeginTimelineScrub())
      return;

    CommitTimelineScrubAt(targetTimeUs);
  }

  internal static bool BeginTimelineScrub()
  {
    if (_timelineScrubActive)
      return true;
    if (_timelineRestartPending)
      return false;
    // A new move replaces one still playing the run's last moment; the drag starts where it is.
    ClearRunEndTarget();
    if (!TryGetTimelineSnapshot(out ReplayTimelinePlaybackSnapshot snapshot) || !snapshot.CanSeek)
      return false;

    _timelineScrubActive = true;
    _timelineScrubWasPaused = snapshot.Paused;
    _timelineScrubOriginTimeUs = snapshot.ElapsedTimeUs;
    if (snapshot.Paused)
    {
      SuspendReplayAt(snapshot.ElapsedTimeUs);
      return true;
    }

    if (TrySetTimelinePaused(true, snapshot.ElapsedTimeUs))
      return true;

    ResetTimelineScrubState();
    return false;
  }

  internal static void CommitTimelineScrub(float normalized)
  {
    if (!_timelineScrubActive)
      return;

    long durationTimeUs = TimelineDurationTimeUs(_activeContext);
    long targetTimeUs = ClampTimelineSeekTime(
      (long)Math.Round(Mathf.Clamp01(normalized) * durationTimeUs),
      durationTimeUs
    );
    CommitTimelineScrubAt(targetTimeUs);
  }

  // Shows the dragged position while the handle moves. The first drag of a replay bakes the level.
  // A cleared run's level plays on under its clear screen, which the timeline holds too: a drag
  // shows it, and on the clear screen a drag shows only it (the run restarts on release). A failed
  // run's drag shows its death for any position past it, and on the fail screen the scene stays as
  // it is until the release.
  internal static void PreviewTimelineScrub(float normalized)
  {
    ActiveReplayContext context = _activeContext;
    if (!_timelineScrubActive || context == null)
      return;
    bool atRunEnd = TryGetControllerState(out States state) && IsAtRunEnd(context, state);
    if (atRunEnd && state != States.Won)
      return;

    long durationTimeUs = TimelineDurationTimeUs(context);
    long targetTimeUs = ClampTimelineSeekTime(
      (long)Math.Round(Mathf.Clamp01(normalized) * durationTimeUs),
      durationTimeUs
    );
    long runEndTimeUs = TimelineRunEndTimeUs(context);
    bool cleared = IsCleared(context);
    if (atRunEnd)
      targetTimeUs = Math.Max(targetTimeUs, runEndTimeUs);
    else if (!cleared)
      targetTimeUs = Math.Min(targetTimeUs, runEndTimeUs);
    if (!TryGetTimelineSongPosition(targetTimeUs, out double targetSongPosition))
      return;
    if (!ReplayScrubPreview.Active)
    {
      if (!TryGetTimelineSongPosition(_timelineScrubOriginTimeUs, out double originSongPosition))
        return;
      if (!ReplayScrubPreview.Begin(originSongPosition))
        return;
    }
    // From the run the planets stop where the clear happens; on the clear screen they orbit there.
    double planetLimit = double.PositiveInfinity;
    if (cleared && !atRunEnd && TryGetTimelineSongPosition(runEndTimeUs, out double clearSongPosition))
      planetLimit = clearSongPosition;
    ReplayScrubPreview.SetPlanetMode(planetLimit, orbitLastFloor: atRunEnd);
    ReplayScrubPreview.SetTarget(targetSongPosition);
  }

  private static void CommitTimelineScrubAt(long targetTimeUs, bool forceRestart = false)
  {
    if (!_timelineScrubActive)
      return;

    bool wasPaused = _timelineScrubWasPaused;
    long originTimeUs = _timelineScrubOriginTimeUs;
    ActiveReplayContext context = _activeContext;
    bool atRunEnd = TryGetControllerState(out States state) && IsAtRunEnd(context, state);
    switch (ReplayTimelineRange.Classify(targetTimeUs, TimelineRunEndTimeUs(context), atRunEnd))
    {
      case ReplayTimelineMove.WithinRunEnd:
      {
        bool shown = ReplayScrubPreview.End() || forceRestart;
        ResetTimelineScrubState();
        MoveWithinRunEnd(targetTimeUs, wasPaused, shown, originTimeUs);
        return;
      }
      case ReplayTimelineMove.BackIntoRun:
        ReplayScrubPreview.End();
        RestartCoveredAt(context, targetTimeUs, wasPaused, originTimeUs);
        return;
      case ReplayTimelineMove.IntoRunEnd:
      {
        // The run's last moment plays under a still of this frame so that ADOFAI clears or fails as
        // recorded, paused or not; then the replay moves on to the position (TickRunEnd).
        bool shown = ReplayScrubPreview.End() || forceRestart;
        long leadInStartUs = ReplayTimelineRange.LeadInStartUs(TimelineRunEndTimeUs(context));
        PlayIntoRunEnd(targetTimeUs, wasPaused);
        ResetTimelineScrubState();
        ReplaySeekCurtain.CoverThen(() => LeadIntoRunEnd(context, leadInStartUs, shown, originTimeUs));
        return;
      }
    }

    // The preview leaves the scene at the dragged position, not where ADOFAI's bookkeeping is. The
    // handoff brings that bookkeeping there and lets the level play on; where it cannot, a restart
    // continues from the position.
    bool previewed = ReplayScrubPreview.End() || forceRestart;
    if (
      previewed ? TryHandOffActiveReplay(targetTimeUs, wasPaused) : TrySeekActiveReplayInPlace(targetTimeUs, wasPaused)
    )
    {
      ResetTimelineScrubState();
      return;
    }

    RestartCoveredAt(context, targetTimeUs, wasPaused, originTimeUs);
  }

  // The restart runs at the end of this frame, under a still of it; the pending flag keeps the
  // timeline from starting another seek in between.
  private static void RestartCoveredAt(
    ActiveReplayContext context,
    long targetTimeUs,
    bool wasPaused,
    long originTimeUs
  )
  {
    _timelineRestartPending = true;
    ResetTimelineScrubState();
    ReplaySeekCurtain.CoverThen(() => RunCoveredRestart(context, targetTimeUs, wasPaused, originTimeUs));
  }

  private static void RunCoveredRestart(
    ActiveReplayContext context,
    long targetTimeUs,
    bool wasPaused,
    long originTimeUs
  )
  {
    _timelineRestartPending = false;
    // The drag paused the level's tweens; ResetScene kills only playing ones.
    LiveTweenFreeze.Release();
    if (context == null || _activeContext != context)
    {
      ReplaySeekCurtain.Hide();
      return;
    }
    if (TryRestartActiveReplayAt(targetTimeUs, wasPaused))
      return;

    // A move past the run's end that could not reach it is dropped with the restart.
    ClearRunEndTarget();
    ReplaySeekCurtain.Hide();
    Main.Instance?.Log("[ReplayTimeline] Native checkpoint restart failed; keeping the current playback position.");
    TrySetTimelinePaused(wasPaused, originTimeUs);
  }

  internal static void CancelTimelineScrub()
  {
    if (!_timelineScrubActive)
      return;

    bool wasPaused = _timelineScrubWasPaused;
    long originTimeUs = _timelineScrubOriginTimeUs;
    if (ReplayScrubPreview.End())
    {
      // The preview moved the scene away from the origin; go back to it properly.
      CommitTimelineScrubAt(originTimeUs, forceRestart: true);
      return;
    }
    ResetTimelineScrubState();
    if (!wasPaused)
      TrySetTimelinePaused(false, originTimeUs);
  }

  // For a return to the editor, which resets the level: the drag ends where it is instead of going
  // back to its origin. The level's tweens it paused play again, so that ADOFAI's ResetScene, which
  // kills only playing ones, takes them too.
  internal static void DropTimelineScrub()
  {
    if (_timelineScrubActive)
    {
      ReplayScrubPreview.End();
      ResetTimelineScrubState();
    }
    LiveTweenFreeze.Release();
  }

  // Pauses the replay's level right after it started, before its music is scheduled: ADOFAI's start
  // waits on scaled time, which stops while paused.
  internal static bool TryPauseForStartHold()
  {
    scrController controller = ADOBase.controller;
    if (controller == null)
      return false;
    if (controller.paused)
      return true;
    CaptureTimelineEditorPauseState();
    SetEditorPausedInPlayMode(true);
    if (controller.TogglePauseGame())
      return true;
    RestoreTimelineEditorPauseState();
    return false;
  }

  // Starts the held level again at the recorded start tile, as the timeline's restart does but as a
  // fresh start: the countdown and the replay's own start run as usual.
  internal static bool TryBeginFromStartHold(int startTile)
  {
    scnGame customLevel = ADOBase.customLevel;
    scrController controller = ADOBase.controller;
    List<scrFloor> floors = ADOBase.lm?.listFloors;
    if (customLevel == null || controller == null || floors == null || startTile < 0 || startTile >= floors.Count)
      return false;

    // Same order as the timeline restart: resume through ADOFAI first, or the start never advances.
    RestoreTimelineEditorPauseState();
    if (controller.paused && controller.TogglePauseGame())
      return false;
    TurnOffAutoplayForReplay();
    GCS.checkpointNum = startTile;
    customLevel.ResetScene(isResetCustomLevel: false);
    NormalizeTimelineFloorLighting(floors, startTile);
    return customLevel.Play(startTile, remakeFloors: false);
  }

  // The replay's recorded hits and misses at their song positions, in order.
  internal static List<TimelineGameplayHit> GetGameplayHitsForTimeline()
  {
    var hits = new List<TimelineGameplayHit>();
    List<ReplayHitContext> contexts = _activeContext?.HitContexts;
    if (contexts == null)
      return hits;
    for (int i = 0; i < contexts.Count; i++)
    {
      ReplayHitContext context = contexts[i];
      if (TryGetTimelineSongPosition(context.TimeUs, out double songPosition))
        hits.Add(new TimelineGameplayHit(songPosition, context.CurrentFloorID, (HitMargin)context.ResolvedHitMargin));
    }
    return hits;
  }

  // The replay's recorded key presses and releases that ADOFAI took as play input, in order. Older
  // recordings without that mark give every key.
  internal static List<TimelineKeyInput> GetKeyInputsForTimeline()
  {
    var keys = new List<TimelineKeyInput>();
    List<RecordedInput> inputs = _activeContext?.Inputs;
    if (inputs == null)
      return keys;
    bool marked = false;
    for (int i = 0; i < inputs.Count && !marked; i++)
      marked = inputs[i].GameplayCounted;
    for (int i = 0; i < inputs.Count; i++)
    {
      RecordedInput input = inputs[i];
      if (marked && !input.GameplayCounted)
        continue;
      if (TryGetTimelineSongPosition(input.TimeUs, out double songPosition))
        keys.Add(new TimelineKeyInput(songPosition, input.Down));
    }
    return keys;
  }

  // The run plays on its own: not dragged, restarted, paused, or past its end.
  internal static bool IsTimelinePlayingUnpaused()
  {
    return !_timelineScrubActive
      && !_timelineRestartPending
      && TryGetControllerState(out States state)
      && state == States.PlayerControl
      && TryGetTimelineSnapshot(out ReplayTimelinePlaybackSnapshot snapshot)
      && snapshot.CanSeek
      && !snapshot.Paused;
  }

  internal static bool TryGetTimelineSongPosition(long replayTimeUs, out double songPosition)
  {
    songPosition = 0d;
    ActiveReplayContext context = _activeContext;
    if (context?.Meta?.gameplayStartSongPosition == null)
      return false;
    // After the clear the replay follows the real clock while the song plays on at its pitch.
    long? clearUs = IsCleared(context) && context.Meta.wonTimeUs is long wonTimeUs && wonTimeUs > 0L ? wonTimeUs : null;
    double songTimeUs = ReplayTimelineRange.SongTimeUs(replayTimeUs, clearUs, CurrentSongPitch());
    if (context.ReplayClockOffsetInitialized)
      songTimeUs += context.ReplayClockOffsetUs;
    songPosition = context.Meta.gameplayStartSongPosition.Value + songTimeUs / 1_000_000d;
    return true;
  }

  private static double CurrentSongPitch()
  {
    scrConductor conductor = ADOBase.conductor;
    AudioSource song = conductor != null ? conductor.song : null;
    return song != null && song.pitch > 0f ? song.pitch : CurrentGameplayRate();
  }

  private static bool IsReplayTimelinePlaybackState(States state)
  {
    return state == States.Countdown
      || state == States.Checkpoint
      || state == States.PlayerControl
      || state == States.Won;
  }

  private static bool CanDisplayTimeline(States state)
  {
    return state == States.Countdown || state == States.Checkpoint || state == States.PlayerControl;
  }

  internal static long TimelineDurationTimeUs(ActiveReplayContext context) =>
    context == null
      ? 0L
      : ReplayTimelineRange.DurationUs(
        context.Result,
        context.Meta?.wonTimeUs,
        context.Meta?.failedTimeUs,
        context.TerminalTimeUs,
        context.Meta?.terminalTimeUs
      );

  internal static long ClampTimelineSeekTime(long targetTimeUs, long durationTimeUs)
  {
    long maximum = Math.Max(0L, durationTimeUs - 1L);
    return Math.Max(0L, Math.Min(targetTimeUs, maximum));
  }

  internal static float ToNormalizedTimelineTime(long replayTimeUs, long durationTimeUs)
  {
    if (durationTimeUs <= 0L)
      return 0f;
    return Mathf.Clamp01((float)((double)replayTimeUs / durationTimeUs));
  }

  private static bool TrySetTimelinePaused(bool paused, long replayTimeUs)
  {
    scrController controller = ADOBase.controller;
    if (controller == null)
      return false;
    if (controller.paused == paused)
    {
      if (paused)
        SuspendReplayAt(replayTimeUs);
      else
      {
        RestoreTimelineEditorPauseState();
        ResumeReplayAt(CurrentReplayTimeOrFallback(replayTimeUs));
      }
      return true;
    }

    if (paused)
    {
      CaptureTimelineEditorPauseState();
      SuspendReplayAt(replayTimeUs);
      SetEditorPausedInPlayMode(true);
      ReplayClock.HoldRealTimeClock(_activeContext, replayTimeUs);
      if (controller.TogglePauseGame())
        return true;

      RestoreTimelineEditorPauseState();
      ResumeReplayAt(replayTimeUs);
      return false;
    }

    if (controller.TogglePauseGame())
      return false;

    RestoreTimelineEditorPauseState();
    ResumeReplayAt(CurrentReplayTimeOrFallback(replayTimeUs));
    return true;
  }

  private static long CurrentReplayTimeOrFallback(long fallbackTimeUs)
  {
    ActiveReplayContext context = _activeContext;
    if (context != null && context.RealTimeClockStarted)
      return ReplayClock.TryComputeReplayTimeUs(context, out long realTimeUs, out _) ? realTimeUs : fallbackTimeUs;
    scrConductor conductor = ADOBase.conductor;
    if (
      context?.Meta?.gameplayStartSongPosition == null
      || conductor == null
      || conductor.song == null
      || conductor.song.pitch <= 0f
    )
      return fallbackTimeUs;

    double songPosition;
    if (!GCS.d_oldConductor && !GCS.d_webglConductor)
    {
      songPosition =
        (conductor.dspTime - conductor.dspTimeSong - scrConductor.calibration_i) * conductor.song.pitch
        - conductor.addoffset;
    }
    else
    {
      songPosition = conductor.song.time - scrConductor.calibration_i - conductor.addoffset / conductor.song.pitch;
    }

    double replayTimeUs = (songPosition - context.Meta.gameplayStartSongPosition.Value) * 1_000_000d;
    if (double.IsNaN(replayTimeUs) || double.IsInfinity(replayTimeUs))
      return fallbackTimeUs;
    if (replayTimeUs >= long.MaxValue)
      return long.MaxValue;
    if (replayTimeUs <= long.MinValue)
      return long.MinValue;
    return ReplayClock.ApplyRuntimeOffset(context, (long)replayTimeUs);
  }

  // Forward seeks move the paused game in place: ADOFAI's own scrub pieces put the music, planets
  // and effects at the target, and only what lies between now and the target runs. Returns false,
  // before touching anything, when the checkpoint restart has to do it instead.
  // After a drag: the timeline already shows the target, and ReplayTimelineHandoff lets ADOFAI
  // play on from it without a restart.
  private static bool TryHandOffActiveReplay(long targetTimeUs, bool stayPaused)
  {
    if (!TryGetSeekTarget(ref targetTimeUs, out ActiveReplayContext context, out double targetSongPosition))
      return false;
    if (!ReplayTimelineHandoff.TryHandOff(targetSongPosition, out int floorIndex, out string reason))
    {
      Main.Instance?.Log("[ReplayTimeline] Handing the drag over is not possible here (" + reason + "); restarting.");
      return false;
    }
    FinishSeekWithoutRestart(context, targetTimeUs, floorIndex, stayPaused);
    return true;
  }

  private static bool TryGetSeekTarget(
    ref long targetTimeUs,
    out ActiveReplayContext context,
    out double targetSongPosition
  )
  {
    context = _activeContext;
    targetSongPosition = double.NaN;
    if (context?.Meta?.gameplayStartSongPosition == null || ADOBase.controller == null)
      return false;
    if (!TryGetControllerState(out States state) || state != States.PlayerControl)
      return false;
    targetTimeUs = ClampTimelineSeekTime(targetTimeUs, TimelineDurationTimeUs(context));
    long rawTargetTimeUs = targetTimeUs;
    if (context.ReplayClockOffsetInitialized)
      rawTargetTimeUs += context.ReplayClockOffsetUs;
    targetSongPosition = context.Meta.gameplayStartSongPosition.Value + rawTargetTimeUs / 1_000_000d;
    return true;
  }

  private static bool TrySeekActiveReplayInPlace(long targetTimeUs, bool stayPaused)
  {
    if (!TryGetSeekTarget(ref targetTimeUs, out ActiveReplayContext context, out double targetSongPosition))
      return false;

    if (!ReplayInPlaceSeek.TrySeekForward(targetSongPosition, out int floorIndex, out string reason))
    {
      if (reason != "not_forward")
        Main.Instance?.Log(
          "[ReplayTimeline] Seeking in place is not possible here (" + reason + "); restarting from a checkpoint."
        );
      return false;
    }
    FinishSeekWithoutRestart(context, targetTimeUs, floorIndex, stayPaused);
    return true;
  }

  // The replay's side of a seek that moved the game without restarting it: lit floors, the
  // recorded input and key feed, the mods' events, the judgments so far, and playing on or not.
  private static void FinishSeekWithoutRestart(
    ActiveReplayContext context,
    long targetTimeUs,
    int floorIndex,
    bool stayPaused
  )
  {
    List<scrFloor> floors = ADOBase.lm.listFloors;
    NormalizeTimelineFloorLighting(floors, floorIndex);

    long nowTicks = ReplaySessions.NowTicks;
    context.NativeInputPlayer?.SkipTo(targetTimeUs);
    context.KeyFeed?.SkipTo(targetTimeUs, nowTicks);
    ReplaySessions.SeekEvents(targetTimeUs, nowTicks);
    ResetReplayHeldInputState();
    context.HitContextPlayer?.ResetToAndRebuildJudgments(ADOBase.controller);
    ReplayPlaybackCoordinator.OnReplayTimeAdvanced(targetTimeUs);
    if (stayPaused)
    {
      // Still suspended from the scrub's start; suspend again so the camera and microphone wait
      // at the new position.
      _playbackPauseSuspended = false;
      SuspendReplayAt(targetTimeUs);
    }
    else
    {
      TrySetTimelinePaused(false, targetTimeUs);
    }
  }

  private static bool TryRestartActiveReplayAt(long targetTimeUs, bool pauseAtPlayerControl)
  {
    ActiveReplayContext context = _activeContext;
    scnGame customLevel = ADOBase.customLevel;
    scrController controller = ADOBase.controller;
    var floors = ADOBase.lm?.listFloors;
    if (
      context?.Meta?.gameplayStartSongPosition == null
      || customLevel == null
      || controller == null
      || floors == null
      || floors.Count < 2
    )
      return false;
    if (!TryGetControllerState(out States state) || (state != States.PlayerControl && !IsAtRunEnd(context, state)))
      return false;

    long durationTimeUs = TimelineDurationTimeUs(context);
    targetTimeUs = ClampTimelineSeekTime(targetTimeUs, durationTimeUs);
    long rawTargetTimeUs = targetTimeUs;
    if (context.ReplayClockOffsetInitialized)
      rawTargetTimeUs += context.ReplayClockOffsetUs;
    double targetSongTime = context.Meta.gameplayStartSongPosition.Value + rawTargetTimeUs / 1_000_000d;
    int floorIndex = FindTimelineSeekFloor(targetSongTime);
    if (floorIndex < 1)
      floorIndex = 1;
    if (floorIndex >= floors.Count)
      floorIndex = floors.Count - 1;
    if (floors[floorIndex].entryTime > targetSongTime && floorIndex > 1)
      floorIndex--;

    context.NativeInputPlayer?.SkipTo(targetTimeUs);
    context.KeyFeed?.SkipTo(targetTimeUs, ReplaySessions.NowTicks);
    ReplaySessions.SeekEvents(targetTimeUs, ReplaySessions.NowTicks);
    context.MicrophonePlayer?.Stop();
    context.WebcamPlayer?.Stop();
    ResetReplayHeldInputState();
    PrepareReplayRunRestart(preserveClockOrigin: true);

    _timelineRestartPending = true;
    _timelineRestartPauseAtPlayerControl = pauseAtPlayerControl;
    try
    {
      // Timeline preview pauses through TogglePauseGame, which also sets Time.timeScale to zero.
      // scnGame.Play only clears controller.paused, so resume through the native path before reset or
      // the checkpoint lead-in never advances.
      RestoreTimelineEditorPauseState();
      if (controller.paused && controller.TogglePauseGame())
        throw new InvalidOperationException("ADOFAI refused to resume before the checkpoint restart.");

      TurnOffAutoplayForReplay();
      GCS.checkpointNum = floorIndex;
      // From the clear or fail screen, as ADOFAI's own retry; the replay plays the run again.
      ReplayPlaybackCoordinator.OnTimelineLeftRunEnd();
      FailScreenTweens.Release();
      customLevel.ResetScene(isResetCustomLevel: false);
      NormalizeTimelineFloorLighting(ADOBase.lm?.listFloors, floorIndex);
      bool played = customLevel.Play(floorIndex, remakeFloors: false);
      if (played)
        return true;
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("ReplaySessionService.TryRestartActiveReplayAt", exception);
    }

    _timelineRestartPending = false;
    _timelineRestartPauseAtPlayerControl = false;
    return false;
  }

  private static void NormalizeTimelineFloorLighting(List<scrFloor> floors, int targetFloorIndex)
  {
    if (floors == null)
      return;

    int tileFlashStyle = scrVfx.instance != null ? (int)scrVfx.instance.tileFlashStyle : -1;
    for (int i = 0; i < floors.Count; i++)
    {
      scrFloor floor = floors[i];
      if (floor == null)
        continue;

      bool hasLit = floor.seqID <= targetFloorIndex;
      floor.hasLit = hasLit;
      if (floor.topGlow != null)
      {
        floor.topGlow.gameObject.SetActive(ShouldTimelineTopGlowBeActive(hasLit, tileFlashStyle));
      }
    }
  }

  internal static bool ShouldTimelineTopGlowBeActive(bool hasLit, int tileFlashStyle)
  {
    if (tileFlashStyle == (int)TileFlashStyle.AlwaysOn)
      return true;
    if (tileFlashStyle == (int)TileFlashStyle.AlwaysBlack)
      return false;
    return hasLit;
  }

  private static void CompleteTimelineRestart()
  {
    if (!_timelineRestartPending || _activeContext == null)
      return;

    // A restart that plays the run's last moment before a move past its end keeps the still up.
    if (!_runEndCurtain)
      ReplaySeekCurtain.Hide();
    bool pauseAtPlayerControl = _timelineRestartPauseAtPlayerControl;
    scrUIController.instance?.SetToTransparent();
    scrUIController.instance?.txtCountdown?.GetComponent<scrCountdown>()?.CancelGo();
    if (ADOBase.controller != null)
      ADOBase.controller.goShown = true;
    _timelineRestartPending = false;
    _timelineRestartPauseAtPlayerControl = false;
    if (!TryComputeReplayTimeUs(out long replayTimeUs, out _))
    {
      return;
    }

    ReplayPlaybackSnapshot snapshot = CreatePlaybackSnapshot(replayTimeUs);
    ResetReplayHeldInputState();
    _activeContext.NativeInputPlayer?.ResetTo(snapshot);
    _activeContext.MicrophonePlayer?.ResetTo(snapshot);
    _activeContext.WebcamPlayer?.ResetTo(snapshot);
    _activeContext.HitContextPlayer?.ResetToAndRebuildJudgments(ADOBase.controller);
    _playbackPauseSuspended = false;
    ReplayPlaybackCoordinator.OnReplayTimeAdvanced(replayTimeUs);
    if (pauseAtPlayerControl)
      TrySetTimelinePaused(true, replayTimeUs);
    // The restart ran paused for a moment and may have redrawn the icons; the still comes down now.
    TUFReplay.Replay.Seeking.Timeline.FloorIconRefresh.RedrawAllFloors(ADOBase.lm?.listFloors);
    TUFReplay.Replay.Seeking.Timeline.FloorIconRefresh.PushAllIcons(ADOBase.lm?.listFloors);
  }

  private static int FindTimelineSeekFloor(double targetSongTime)
  {
    int low = 1;
    int high = ADOBase.lm.listFloors.Count - 1;
    while (low < high)
    {
      int middle = low + (high - low) / 2;
      if (ADOBase.lm.listFloors[middle].entryTime < targetSongTime)
        low = middle + 1;
      else
        high = middle;
    }
    return low;
  }

  private static void SuspendReplayAt(long replayTimeUs)
  {
    if (_activeContext == null || _playbackPauseSuspended)
      return;

    ReplayPlaybackSnapshot snapshot = CreatePlaybackSnapshot(replayTimeUs, paused: true);
    _activeContext.NativeInputPlayer?.SkipTo(snapshot.TimelineTimeUs);
    _activeContext.MicrophonePlayer?.ResetTo(snapshot);
    _activeContext.MicrophonePlayer?.Tick(snapshot);
    _activeContext.WebcamPlayer?.ResetTo(snapshot);
    ReplayPlaybackCoordinator.OnReplayTimeAdvanced(replayTimeUs);
    _playbackPauseSuspended = true;
  }

  private static void ResumeReplayAt(long replayTimeUs)
  {
    if (_activeContext == null || !_playbackPauseSuspended)
      return;

    _playbackPauseSuspended = false;
    // Held while the run's last moment plays before a move past its end.
    ReplayPlaybackSnapshot snapshot = CreatePlaybackSnapshot(replayTimeUs, paused: HasRunEndTarget);
    ResetReplayHeldInputState();
    if (GameTakesReplayKeys())
      _activeContext.NativeInputPlayer?.ResetTo(snapshot);
    else
      _activeContext.NativeInputPlayer?.ReleaseAll();
    _activeContext.MicrophonePlayer?.ResetTo(snapshot);
    _activeContext.MicrophonePlayer?.Tick(snapshot);
    _activeContext.WebcamPlayer?.ResetTo(snapshot);
    ReplayPlaybackCoordinator.OnReplayTimeAdvanced(replayTimeUs);
  }

  private static void SetEditorPausedInPlayMode(bool paused)
  {
    if (ADOBase.isLevelEditor && scnEditor.instance != null)
      scnEditor.instance.pausedInPlayMode = paused;
  }

  private static void CaptureTimelineEditorPauseState()
  {
    if (_timelinePauseOwnsEditorState || !ADOBase.isLevelEditor || scnEditor.instance == null)
      return;
    _timelineEditorPausedBeforePause = scnEditor.instance.pausedInPlayMode;
    _timelinePauseOwnsEditorState = true;
  }

  private static void RestoreTimelineEditorPauseState()
  {
    if (!_timelinePauseOwnsEditorState)
      return;
    if (ADOBase.isLevelEditor && scnEditor.instance != null)
      scnEditor.instance.pausedInPlayMode = _timelineEditorPausedBeforePause;
    _timelinePauseOwnsEditorState = false;
    _timelineEditorPausedBeforePause = false;
  }

  private static void ResetTimelineScrubState()
  {
    _timelineScrubActive = false;
    _timelineScrubWasPaused = false;
    _timelineScrubOriginTimeUs = 0L;
  }

  private static void ResetTimelineTransportState()
  {
    ReplayScrubPreview.Invalidate();
    // A replay starting under the hold installs its context behind the still; the hold owns it then.
    ReplayStartHold.OnReplayCleared();
    if (!ReplayStartHold.Active)
      ReplaySeekCurtain.Hide();
    ResetTimelineScrubState();
    ClearRunEndTarget();
    _timelineRestartPending = false;
    _timelineRestartPauseAtPlayerControl = false;
    _timelinePauseOwnsEditorState = false;
    _timelineEditorPausedBeforePause = false;
  }
}
