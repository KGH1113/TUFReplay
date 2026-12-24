using System.Collections.Generic;
using TUFReplay.Activity.Models;
using TUFReplay.ModApi.Playback;
using TUFReplay.Replay.Models;
using TUFReplay.Replay.NativeInput;
using TUFReplay.Replay.Playback;
using TUFReplay.Webcam.Playback;

namespace TUFReplay.Replay.Sessions;

public class ActiveReplayContext
{
  public string OperationId;
  public string RunId;
  public string LevelPath;
  public byte[] GameplayHash;
  public int GameplayHashVersion;
  public string Result;
  public int? TufLevelId;
  public int StartTile;
  public RunJudgmentDifficulty? JudgmentDifficulty;
  public bool NoFailMode;
  public long TerminalTimeUs;
  public string OpenedAtUtc;
  public List<RecordedInput> Inputs;
  public List<ReplayHitContext> HitContexts;
  public ReplayInputScheduler NativeInputScheduler;
  public ReplayNativeInputPlayer NativeInputPlayer;
  public ReplayHitContextPlayer HitContextPlayer;
  public IReplayMicrophonePlayer MicrophonePlayer;
  public IReplayWebcamPlayer WebcamPlayer;
  public ReplayMetadata Meta;
  public bool ReplayClockOffsetInitialized;
  public long ReplayClockOffsetUs;
  public ReplayPlaybackPhase Phase = ReplayPlaybackPhase.Prepared;
  public bool RunStarted;
  public bool RealTimeClockStarted;
  public double RealTimeClockStartedAt;
  public long RealTimeClockStartTimeUs;
  public bool RealTimeClockHeld;
  public int? OriginalGameInputOffsetMs;
  public bool ReplayGameInputOffsetApplied;
  public int? OriginalLevelPitchPercent;
  public bool ReplayPitchApplied;
  public int? OriginalJudgmentDifficulty;
  public bool ReplayJudgmentDifficultyApplied;
  public int? OriginalHitMarginLimit;
  public bool ReplayHitMarginLimitApplied;
  public bool? OriginalNoFailMode;
  public bool ReplayNoFailApplied;
  public bool? OriginalAutoplay;
  internal ReplaySession RunStates;
  internal ReplayKeyFeed KeyFeed;

  // Release held keys before resetting providers. Restore totals only after each
  // provider has its starting counters and all events through the target.
  internal void SeekInputs(long timeUs, long nowTicks)
  {
    NativeInputPlayer?.SkipTo(timeUs);
    KeyFeed?.SkipTo(timeUs, nowTicks);
    ReplaySessions.SeekEvents(timeUs, nowTicks);
    KeyFeed?.RestoreCounts(nowTicks);
  }
}
