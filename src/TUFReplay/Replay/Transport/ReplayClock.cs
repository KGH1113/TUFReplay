using TUFReplay.Replay.Sessions;

namespace TUFReplay.Replay.Transport;

public static class ReplayClock
{
  // After the clear or the death, replay time follows the real clock, as it was recorded. It
  // stands still while the game is paused, and a timeline move sets it.
  public static void EnterWon(ActiveReplayContext context) => StartRealTimeClock(context, context?.Meta?.wonTimeUs);

  public static void EnterFailed(ActiveReplayContext context) =>
    StartRealTimeClock(context, context?.Meta?.failedTimeUs);

  private static void StartRealTimeClock(ActiveReplayContext context, long? startTimeUs)
  {
    if (context == null || context.RealTimeClockStarted)
      return;

    long fallback = TryComputeReplayTimeUs(context, out long replayTimeUs, out _) ? replayTimeUs : 0L;

    context.RealTimeClockStartTimeUs = startTimeUs ?? fallback;
    context.RealTimeClockStartedAt = UnityEngine.Time.realtimeSinceStartupAsDouble;
    context.RealTimeClockHeld = false;
    context.RealTimeClockStarted = true;
  }

  // Stops the real clock at a time, as the game's pause does.
  public static void HoldRealTimeClock(ActiveReplayContext context, long timeUs)
  {
    if (context == null || !context.RealTimeClockStarted)
      return;
    context.RealTimeClockStartTimeUs = timeUs;
    context.RealTimeClockHeld = true;
  }

  // Sets the real clock to a time; it runs on from there unless the game is paused.
  public static void MoveRealTimeClock(ActiveReplayContext context, long timeUs, double now, bool paused)
  {
    if (context == null || !context.RealTimeClockStarted)
      return;
    context.RealTimeClockStartTimeUs = timeUs;
    context.RealTimeClockStartedAt = now;
    context.RealTimeClockHeld = paused;
  }

  internal static long RealTimeNowUs(ActiveReplayContext context, double now, bool paused)
  {
    if (paused && !context.RealTimeClockHeld)
    {
      context.RealTimeClockStartTimeUs = RunningRealTimeUs(context, now);
      context.RealTimeClockHeld = true;
    }
    else if (!paused && context.RealTimeClockHeld)
    {
      context.RealTimeClockStartedAt = now;
      context.RealTimeClockHeld = false;
    }
    return context.RealTimeClockHeld ? context.RealTimeClockStartTimeUs : RunningRealTimeUs(context, now);
  }

  private static long RunningRealTimeUs(ActiveReplayContext context, double now) =>
    context.RealTimeClockStartTimeUs + (long)(System.Math.Max(0d, now - context.RealTimeClockStartedAt) * 1_000_000d);

  public static bool TryComputeReplayTimeUs(ActiveReplayContext context, out long nowUs, out string reason)
  {
    nowUs = 0L;
    reason = null;

    if (context?.Meta == null)
    {
      reason = "meta_missing";
      return false;
    }

    if (context.RealTimeClockStarted)
    {
      nowUs = RealTimeNowUs(
        context,
        UnityEngine.Time.realtimeSinceStartupAsDouble,
        ADOBase.controller != null && ADOBase.controller.paused
      );
      return true;
    }

    if (!TryComputeRawReplayTimeUs(context, out long rawTimeUs, out reason))
      return false;

    nowUs = ApplyRuntimeOffset(context, rawTimeUs);
    return true;
  }

  public static bool TryComputeRawReplayTimeUs(ActiveReplayContext context, out long nowUs, out string reason)
  {
    nowUs = 0L;
    reason = null;

    if (context?.Meta == null)
    {
      reason = "meta_missing";
      return false;
    }

    if (ADOBase.conductor == null)
    {
      reason = "conductor_missing";
      return false;
    }

    if (!ADOBase.conductor.gameObject.activeInHierarchy)
    {
      reason = "conductor_inactive";
      return false;
    }

    if (
      !ADOBase.conductor.hasSongStarted
      || ADOBase.conductor.song == null
      || ADOBase.conductor.crotchetAtStart <= 0d
      || ADOBase.conductor.song.pitch <= 0f
      || float.IsNaN(ADOBase.conductor.song.pitch)
      || float.IsInfinity(ADOBase.conductor.song.pitch)
    )
    {
      reason = "conductor_timeline_uninitialized";
      return false;
    }

    if (!context.Meta.gameplayStartSongPosition.HasValue)
    {
      reason = "gameplay_start_song_position_missing";
      return false;
    }

    double start = context.Meta.gameplayStartSongPosition.Value;
    double songPosition = ADOBase.conductor.songposition_minusi;
    if (
      double.IsNaN(start)
      || double.IsInfinity(start)
      || double.IsNaN(songPosition)
      || double.IsInfinity(songPosition)
    )
    {
      reason = "song_position_invalid";
      return false;
    }

    nowUs = (long)((songPosition - start) * 1_000_000d);
    return true;
  }

  public static void AlignRuntimeTime(ActiveReplayContext context, long rawTimeUs, long targetTimeUs)
  {
    if (context == null)
      return;
    context.ReplayClockOffsetUs = rawTimeUs - targetTimeUs;
    context.ReplayClockOffsetInitialized = true;
  }

  public static long ApplyRuntimeOffset(ActiveReplayContext context, long rawTimeUs) =>
    context?.ReplayClockOffsetInitialized == true ? rawTimeUs - context.ReplayClockOffsetUs : rawTimeUs;
}
