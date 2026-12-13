using System;

namespace TUFReplay.Replay.Timeline;

internal enum ReplayTimelineMove
{
  WithinRun,
  IntoRunEnd,
  WithinRunEnd,
  BackIntoRun,
}

// A replay's timeline runs from the gameplay start past the run's end (the clear or the death)
// to the recorded editor return or retry, so the clear or fail screen is on it too.
internal static class ReplayTimelineRange
{
  // How much of the run a move past its end plays first, so ADOFAI clears or fails as recorded.
  internal const long RunEndLeadInUs = 250_000L;

  internal static long RunEndUs(string result, long? wonTimeUs, long? failedTimeUs, long terminalTimeUs)
  {
    if (string.Equals(result, "cleared", StringComparison.OrdinalIgnoreCase) && wonTimeUs is long won && won > 0L)
      return won;
    if (
      string.Equals(result, "failed", StringComparison.OrdinalIgnoreCase)
      && failedTimeUs is long failed
      && failed >= 0L
    )
      return failed;
    return Math.Max(0L, terminalTimeUs);
  }

  internal static long DurationUs(
    string result,
    long? wonTimeUs,
    long? failedTimeUs,
    long terminalTimeUs,
    long? recordedTerminalTimeUs
  )
  {
    long runEnd = RunEndUs(result, wonTimeUs, failedTimeUs, terminalTimeUs);
    return Math.Max(runEnd, Math.Max(terminalTimeUs, recordedTerminalTimeUs ?? 0L));
  }

  internal static ReplayTimelineMove Classify(long targetUs, long runEndUs, bool atRunEnd)
  {
    if (atRunEnd)
      return targetUs >= runEndUs ? ReplayTimelineMove.WithinRunEnd : ReplayTimelineMove.BackIntoRun;
    return targetUs >= runEndUs ? ReplayTimelineMove.IntoRunEnd : ReplayTimelineMove.WithinRun;
  }

  internal static long LeadInStartUs(long runEndUs) => Math.Max(0L, runEndUs - RunEndLeadInUs);

  // Song time from the gameplay start, in µs, at a replay time. Up to the clear the replay's time is
  // song time; after it the replay follows the real clock while the song plays on at its pitch.
  internal static double SongTimeUs(long replayTimeUs, long? clearUs, double pitch) =>
    clearUs is long clear && replayTimeUs > clear ? clear + (replayTimeUs - clear) * pitch : replayTimeUs;
}
