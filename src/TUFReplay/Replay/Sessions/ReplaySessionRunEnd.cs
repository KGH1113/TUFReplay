using System;
using MonsterLove.StateMachine;
using TUFReplay.ModApi.Playback;
using TUFReplay.Replay.Playback;
using TUFReplay.Replay.Preparation;
using TUFReplay.Replay.Seeking;
using TUFReplay.Replay.Seeking.Timeline;
using TUFReplay.Replay.Timeline;
using TUFReplay.Replay.Transport;
using UnityEngine;

namespace TUFReplay.Replay.Sessions;

// The timeline goes on past the run's end, through the clear or fail screen, to the recorded editor
// return or retry. The replay follows the real clock there while ADOFAI stays on that screen.
// - On the clear screen the level plays on: the song, its effects and tweens, and the planets
//   orbiting the last floor. A move puts all of it at the position from the baked timeline
//   (ReplayTimelineHandoff.TryShowClearScreen), back or forward, and a drag there shows it.
// - On the fail screen only the tweens running at the death move on, until they end. A move puts
//   them at the position (FailScreenTweens); the death animation only goes forward.
// - A move from the run into that part plays the run's last moment under a still of the release,
//   with the game's sound off and the replay's microphone and camera held, so that ADOFAI clears
//   or fails as recorded; then it moves on to the position and the still comes down.
// - A move from there back into the run restarts at the position, as ADOFAI's retry does.
// The replay's time, microphone, camera, key feed and mods' events always move with it.
public static partial class ReplaySessionService
{
  // How far past the run's end the replay may get without ending it before the move is dropped.
  private const long RunEndArrivalGraceUs = 1_000_000L;

  // A safety net for a run's last moment that never ends the run; one that plays past the run's end
  // is dropped sooner (RunEndArrivalGraceUs).
  private const double RunEndLeadInTimeoutSeconds = 15d;

  private static long _runEndTargetUs = -1L;
  private static bool _runEndTargetStaysPaused;
  private static double _runEndTargetSetAt;
  private static bool _runEndCurtain;
  private static float? _mutedListenerVolume;

  private static bool HasRunEndTarget => _runEndTargetUs >= 0L;

  internal static long TimelineRunEndTimeUs(ActiveReplayContext context) =>
    context == null
      ? 0L
      : ReplayTimelineRange.RunEndUs(
        context.Result,
        context.Meta?.wonTimeUs,
        context.Meta?.failedTimeUs,
        context.TerminalTimeUs
      );

  private static bool IsAtRunEnd(ActiveReplayContext context, States state) =>
    context != null
    && context.RealTimeClockStarted
    && (state == States.Won || state == States.Fail || state == States.Fail2);

  private static bool IsCleared(ActiveReplayContext context) =>
    string.Equals(context?.Result, "cleared", StringComparison.OrdinalIgnoreCase);

  // The state ADOFAI's state machine has entered: none while a change is still in transition.
  private static bool TryGetSettledControllerState(out States state)
  {
    state = default;
    scrController controller = ADOBase.controller;
    if (controller == null)
      return false;
    try
    {
      StateEngine machine = controller.stateMachine;
      if (machine == null || machine.IsInTransition || !(machine.GetState() is States settled))
        return false;
      state = settled;
      return true;
    }
    catch (Exception)
    {
      return false;
    }
  }

  // ADOFAI restarts the level on any key pressed on its fail screen.
  private static bool GameTakesReplayKeys() =>
    !TryGetControllerState(out States state) || (state != States.Fail && state != States.Fail2);

  // ADOFAI is about to start the death animation: the tweens running now are the fail screen's.
  internal static void OnPlayerDying()
  {
    ActiveReplayContext context = _activeContext;
    if (context != null && ReplayPlaybackCoordinator.ResolveFailScreenEndTimeUs(context.Meta, context.Result) != null)
      FailScreenTweens.Capture();
  }

  private static void PlayIntoRunEnd(long targetTimeUs, bool stayPaused)
  {
    _runEndTargetUs = targetTimeUs;
    _runEndTargetStaysPaused = stayPaused;
    _runEndTargetSetAt = Time.realtimeSinceStartupAsDouble;
    _runEndCurtain = true;
    if (_mutedListenerVolume == null)
    {
      _mutedListenerVolume = AudioListener.volume;
      AudioListener.volume = 0f;
    }
  }

  private static void ClearRunEndTarget()
  {
    DropRunEndTarget();
    LiftRunEndCover();
  }

  private static void DropRunEndTarget()
  {
    _runEndTargetUs = -1L;
    _runEndTargetStaysPaused = false;
  }

  private static void LiftRunEndCover()
  {
    if (_mutedListenerVolume is float volume)
    {
      _mutedListenerVolume = null;
      AudioListener.volume = volume;
    }
    if (_runEndCurtain)
    {
      _runEndCurtain = false;
      ReplaySeekCurtain.Hide();
    }
  }

  // Under the still: plays from the run's last moment, by a handoff after a drag, an in-place seek,
  // or else a restart, which leaves the still up for the arrival.
  private static void LeadIntoRunEnd(ActiveReplayContext context, long leadInStartUs, bool previewed, long originTimeUs)
  {
    if (context == null || _activeContext != context || !HasRunEndTarget)
    {
      // The move was replaced or dropped before this still went up.
      ClearRunEndTarget();
      ReplaySeekCurtain.Hide();
      return;
    }
    if (
      previewed
        ? TryHandOffActiveReplay(leadInStartUs, stayPaused: false)
        : TrySeekActiveReplayInPlace(leadInStartUs, stayPaused: false)
    )
      return;
    RunCoveredRestart(context, leadInStartUs, wasPaused: false, originTimeUs);
  }

  // Moves on once ADOFAI is on its clear or fail screen, outside its own clear or death call. Its
  // state machine makes an asked state its own only after a transition coroutine (even the default
  // exit is one), a frame or so later, and reads the old state until then; moved in that frame,
  // the clear screen's level would stay where it was entered. A replay that ended otherwise than
  // recorded stays where it is.
  internal static void TickRunEnd()
  {
    if (!HasRunEndTarget)
      return;
    ActiveReplayContext context = _activeContext;
    if (context == null || !TryGetSettledControllerState(out States state) || !IsAtRunEnd(context, state))
    {
      if (Time.realtimeSinceStartupAsDouble - _runEndTargetSetAt > RunEndLeadInTimeoutSeconds)
        ClearRunEndTarget();
      return;
    }
    string recorded = state == States.Won ? "cleared" : "failed";
    if (!string.Equals(context.Result, recorded, StringComparison.OrdinalIgnoreCase))
    {
      ClearRunEndTarget();
      return;
    }
    long targetTimeUs = _runEndTargetUs;
    bool stayPaused = _runEndTargetStaysPaused;
    // Dropped first, so the microphone and camera play at the position; the still and the sound
    // come back once everything is there.
    DropRunEndTarget();
    MoveWithinRunEnd(targetTimeUs, stayPaused, previewed: false, TimelineRunEndTimeUs(_activeContext));
    LiftRunEndCover();
  }

  // The run's last moment went by without ending it, as when the replay drifted off the recording.
  private static void DropRunEndTargetIfPassed(long nowUs)
  {
    if (HasRunEndTarget && nowUs > TimelineRunEndTimeUs(_activeContext) + RunEndArrivalGraceUs)
      ClearRunEndTarget();
  }

  // previewed: a drag showed the position. fromTimeUs: where the replay was before the move.
  private static void MoveWithinRunEnd(long targetTimeUs, bool stayPaused, bool previewed, long fromTimeUs)
  {
    ActiveReplayContext context = _activeContext;
    scrController controller = ADOBase.controller;
    if (context == null || controller == null || !context.RealTimeClockStarted)
      return;

    ReplayClock.MoveRealTimeClock(context, targetTimeUs, Time.realtimeSinceStartupAsDouble, controller.paused);
    long nowTicks = ReplaySessions.NowTicks;
    context.NativeInputPlayer?.SkipTo(targetTimeUs);
    context.KeyFeed?.SkipTo(targetTimeUs, nowTicks);
    ReplaySessions.SeekEvents(targetTimeUs, nowTicks);
    MoveRunEndScene(context, targetTimeUs, fromTimeUs, previewed);

    // Suspending again puts the camera and microphone at the position; resuming plays them there.
    _playbackPauseSuspended = false;
    if (controller.paused)
    {
      SuspendReplayAt(targetTimeUs);
      if (!stayPaused)
        TrySetTimelinePaused(false, targetTimeUs);
      return;
    }
    if (stayPaused)
    {
      TrySetTimelinePaused(true, targetTimeUs);
      return;
    }
    ReplayPlaybackSnapshot snapshot = CreatePlaybackSnapshot(targetTimeUs, paused: false);
    context.MicrophonePlayer?.ResetTo(snapshot);
    context.WebcamPlayer?.ResetTo(snapshot);
  }

  private static void MoveRunEndScene(ActiveReplayContext context, long targetTimeUs, long fromTimeUs, bool previewed)
  {
    if (!TryGetControllerState(out States state))
      return;
    if (state == States.Won)
    {
      if (!TryGetTimelineSongPosition(targetTimeUs, out double songPosition))
        return;
      if (ReplayTimelineHandoff.TryShowClearScreen(songPosition, resync: !previewed, out string reason))
        return;
      Main.Instance?.Log(
        "[ReplayTimeline] The clear screen cannot be put at the position (" + reason + "); only its music moves."
      );
      if (ADOBase.conductor != null)
        ReplaySongSeek.PlayOnAt(ADOBase.conductor, songPosition);
      return;
    }
    if (state != States.Fail && state != States.Fail2)
      return;
    long deathTimeUs = TimelineRunEndTimeUs(context);
    float secondsSinceDeath = (float)(Math.Max(0L, targetTimeUs - deathTimeUs) / 1_000_000d);
    float forward = (float)(Math.Max(0L, targetTimeUs - fromTimeUs) / 1_000_000d);
    FailScreenTweens.MoveTo(secondsSinceDeath, forward);
  }
}
