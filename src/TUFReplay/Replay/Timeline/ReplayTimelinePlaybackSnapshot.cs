namespace TUFReplay.Replay.Timeline;

internal readonly struct ReplayTimelinePlaybackSnapshot
{
  public ReplayTimelinePlaybackSnapshot(
    string runId,
    long elapsedTimeUs,
    long durationTimeUs,
    long runEndTimeUs,
    bool paused,
    bool canTogglePause,
    bool canSeek
  )
  {
    RunId = runId;
    ElapsedTimeUs = elapsedTimeUs;
    DurationTimeUs = durationTimeUs;
    RunEndTimeUs = runEndTimeUs;
    Paused = paused;
    CanTogglePause = canTogglePause;
    CanSeek = canSeek;
  }

  public string RunId { get; }
  public long ElapsedTimeUs { get; }
  public long DurationTimeUs { get; }

  // Where the run ended (the clear or the death); the rest is the recording after it.
  public long RunEndTimeUs { get; }
  public bool Paused { get; }
  public bool CanTogglePause { get; }
  public bool CanSeek { get; }
}
