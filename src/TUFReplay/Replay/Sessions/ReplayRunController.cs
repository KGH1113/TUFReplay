using TUFReplay.Replay.Models;

namespace TUFReplay.Replay.Sessions;

public static class ReplayRunController
{
  public static bool ShouldInitializeFromPreRoll(ActiveReplayContext context)
  {
    return context != null && !context.RunStarted && context.Phase == ReplayPlaybackPhase.Prepared;
  }

  public static bool ShouldInitializeFromPlayerControl(ActiveReplayContext context)
  {
    return context != null && !context.RunStarted && context.Phase == ReplayPlaybackPhase.Prepared;
  }

  public static bool ShouldAlignPlayerControlOrigin(ActiveReplayContext context) =>
    context != null && context.StartTile == 0 && !context.ReplayClockOffsetInitialized;

  public static void MarkRestartPrepared(ActiveReplayContext context, bool preserveClockOrigin = false)
  {
    if (context == null)
      return;
    context.NativeInputPlayer?.ReleaseAll();
    context.Phase = ReplayPlaybackPhase.Prepared;
    context.RunStarted = false;
    context.RealTimeClockStarted = false;
    context.RealTimeClockStartedAt = 0d;
    context.RealTimeClockStartTimeUs = 0L;
    context.RealTimeClockHeld = false;
    if (!preserveClockOrigin)
    {
      context.ReplayClockOffsetInitialized = false;
      context.ReplayClockOffsetUs = 0L;
    }
  }
}
