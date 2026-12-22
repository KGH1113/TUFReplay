namespace TUFReplay.Activity.Models;

public class RunRecord
{
  public string Id;
  public string AppSessionId;
  public string LevelSessionId;
  public int? TufLevelId;
  public int RunIndex;
  public int SegmentGroupIndex;

  public string StartedAtUtc;
  public string EndedAtUtc;

  public int LevelTileCount;
  public int StartTile;
  public int? LastTile;

  public string Result;
  public bool NoFailMode;

  public double? GameplayStartSongPosition;
  public int? LevelPitchPercent;
  public float? EffectivePitch;
  public float? XAccuracy;
  public RunJudgmentDifficulty? JudgmentDifficulty;
  public RunJudgmentSystem JudgmentSystem;
  public JudgmentCounts JudgmentCounts = new JudgmentCounts();
  public byte[] GameplayHash;
  public int? GameplayHashVersion;
  public byte[] GameplayHashV5;

  public int InputCount;
  public int HitContextCount;
  public long InputCsvBytes;
  public long HitContextCsvBytes;
  public long MicrophoneRecordingBytes;
  public int? MicrophoneSampleRate;
  public int? MicrophoneChannels;
  public long? MicrophoneFrameCount;
  public bool MicrophoneRecordingPermanent;
  public string MicrophoneRecordingExpiresAtUtc;
  public long CameraRecordingBytes;
  public bool CameraRecordingPermanent;
  public string CameraRecordingExpiresAtUtc;
  public bool ReplayPlayable;
  public string ReplayUnavailableReason;
  public bool Locked;

  /// <summary>The video last made from this run is still where it was saved.</summary>
  public bool HasRenderedVideo;
  public TUFReplay.YouTube.Models.YouTubeVideoRecord YouTubeVideo;
  public TUFReplay.Replay.Models.ReplayArtifact ReplayArtifact;

  /// <summary>
  /// A full run from tile zero at the level's own speed or faster; a No-Fail run counts only
  /// without a Miss or Overload. Same rule as <c>ActivityRepository.ClearRunCondition</c> and the
  /// web's <c>runOutcome</c>.
  /// </summary>
  public bool IsClear =>
    (
      string.Equals(Result, "cleared", System.StringComparison.OrdinalIgnoreCase)
      || string.Equals(Result, "completed", System.StringComparison.OrdinalIgnoreCase)
    )
    && StartTile == 0
    && (!NoFailMode || (JudgmentCounts != null && JudgmentCounts.Miss == 0 && JudgmentCounts.Overload == 0))
    && !PlayedSlowerThanLevel;

  /// <summary>
  /// Played below the level's pitch, like Ctrl+Space at 75% or a slower speed trial. Float pitches
  /// miss by a hair, so only a drop past 0.01% counts. A run without both pitches counts as full
  /// speed: a clear wrongly left unlocked would lose its recordings.
  /// </summary>
  private bool PlayedSlowerThanLevel =>
    TUFReplay.Replay.Models.RecordedSpeedMultiplier.From(LevelPitchPercent, EffectivePitch, null) < 0.9999f;

  /// <summary>Mod states captured for this run, saved in the same transaction.</summary>
  internal TUFReplay.ModApi.Models.CapturedRunStates RunStates;

  /// <summary>
  /// A separate record for the row saved when the run ends, so the writer thread fills it while
  /// the game keeps completing this one.
  /// </summary>
  internal RunRecord Copy() => (RunRecord)MemberwiseClone();
}
