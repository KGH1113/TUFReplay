using System;
using System.Collections.Generic;
using TUFReplay.Replay.Models;
using TUFReplay.Replay.Playback;
using TUFReplay.Replay.Transport;
using UnityEngine;

namespace TUFReplay.Replay.Sessions;

public static partial class ReplaySessionService
{
  public static bool ShouldBlockOriginalHit()
  {
    return ShouldSuppressGameplayInput();
  }

  public static bool ShouldSuppressGameplayInput()
  {
    if (_activeContext == null)
      return false;

    if (!_activeContext.RunStarted)
    {
      return ReplayRunController.ShouldInitializeFromPlayerControl(_activeContext)
        && TryGetControllerState(out States state)
        && state == States.PlayerControl;
    }

    ReplayPlaybackPhase phase = _activeContext.Phase;
    return phase == ReplayPlaybackPhase.Armed
      || phase == ReplayPlaybackPhase.Running
      || phase == ReplayPlaybackPhase.Won;
  }

  private static bool ShouldUseReplayNoFail()
  {
    return ReplayFailPolicy.ShouldUseReplayNoFail(_activeContext);
  }

  public static void ApplyReplayNoFailNow()
  {
    if (_activeContext == null || ADOBase.controller == null)
      return;

    if (!_activeContext.ReplayNoFailApplied)
    {
      _activeContext.OriginalNoFailMode = ADOBase.controller.noFail;
      _activeContext.ReplayNoFailApplied = true;
    }

    ReplayFailPolicy.ApplyReplayNoFail(ShouldUseReplayNoFail());
  }

  // Autoplay must be off while a replay plays: ADOFAI would hit for the replay, and starting the
  // level with it on skips the countdown (scnGame.Play: forceNoCountdown = RDC.auto && seqID == 0),
  // so the replay's input, camera and microphone line up to a start the run never had. The editor's
  // A key turns it on easily. The player's setting comes back when the replay ends.
  internal static void TurnOffAutoplayForReplay()
  {
    if (_activeContext == null)
      return;
    if (!_activeContext.OriginalAutoplay.HasValue)
      _activeContext.OriginalAutoplay = RDC.auto;
    if (RDC.auto)
    {
      RDC.auto = false;
    }
  }

  private static void RestoreReplayAutoplay()
  {
    if (_activeContext?.OriginalAutoplay == null)
      return;
    RDC.auto = _activeContext.OriginalAutoplay.Value;
    _activeContext.OriginalAutoplay = null;
  }

  private static void RestoreReplayNoFail()
  {
    if (_activeContext?.ReplayNoFailApplied != true || !_activeContext.OriginalNoFailMode.HasValue)
      return;

    ReplayFailPolicy.ApplyReplayNoFail(_activeContext.OriginalNoFailMode.Value);
    _activeContext.ReplayNoFailApplied = false;
  }

  public static bool ShouldSuppressReplayMarkFail()
  {
    return _activeContext?.RunStarted == true && _suppressReplayMarkFail;
  }

  public static void AllowReplayMarkFailOnce()
  {
    _suppressReplayMarkFail = false;
  }

  public static void SuppressReplayMarkFail()
  {
    if (_activeContext?.RunStarted == true)
      _suppressReplayMarkFail = true;
  }

  public static void UpdateActiveMicrophoneLatency(int latencyMs)
  {
    IReplayMicrophonePlayer player = _activeContext?.MicrophonePlayer;
    if (player == null || !TryComputeReplayTimeUs(out long replayTimeUs, out _))
      return;
    player.UpdateLatency(latencyMs, CreatePlaybackSnapshot(replayTimeUs));
  }

  public static void UpdateActiveMicrophoneVolume(MicrophoneVolume volume) =>
    _activeContext?.MicrophonePlayer?.UpdateVolume(volume);

  public static void ApplyReplayGameInputOffsetNow()
  {
    if (_activeContext?.Meta?.gameInputOffsetMs == null || _activeContext.ReplayGameInputOffsetApplied)
      return;

    try
    {
      _activeContext.OriginalGameInputOffsetMs = scrConductor.currentPreset.inputOffset;
      scrConductor.currentPreset.inputOffset = _activeContext.Meta.gameInputOffsetMs.Value;
      _activeContext.ReplayGameInputOffsetApplied = true;
    }
    catch (Exception exception)
    {
      Main.Instance?.Log(
        "[Replay/Configuration] Could not apply recorded game input offset. error=" + exception.Message
      );
    }
  }

  public static void ApplyReplayPitchNow()
  {
    if (_activeContext?.Meta?.levelPitchPercent == null)
      return;
    if (_activeContext.ReplayPitchApplied)
      return;

    int? originalPitch = ReplayPitchService.GetEditorPitch();
    if (!originalPitch.HasValue)
      return;

    ReplayPitchApplyResult result = ReplayPitchService.ApplyToEditorLevelData(
      _activeContext.Meta.levelPitchPercent.Value
    );
    if (result != ReplayPitchApplyResult.Applied)
      return;

    _activeContext.OriginalLevelPitchPercent = originalPitch;
    _activeContext.ReplayPitchApplied = true;
  }

  public static void ApplyReplayJudgmentDifficultyNow()
  {
    if (_activeContext?.JudgmentDifficulty.HasValue != true)
      return;
    if (_activeContext.ReplayJudgmentDifficultyApplied)
      return;

    Difficulty difficulty = (Difficulty)(int)_activeContext.JudgmentDifficulty.Value;
    if (!Enum.IsDefined(typeof(Difficulty), difficulty))
      return;

    _activeContext.OriginalJudgmentDifficulty = (int)GCS.difficulty;
    GCS.difficulty = difficulty;
    _activeContext.ReplayJudgmentDifficultyApplied = true;
  }

  public static void ApplyReplayHitMarginLimitNow()
  {
    if (_activeContext == null)
      return;
    string recorded = _activeContext.Meta?.hitMarginLimit;
    if (string.IsNullOrEmpty(recorded) || !Enum.TryParse(recorded, false, out HitMarginLimit limit))
      return;
    if (!Enum.IsDefined(typeof(HitMarginLimit), limit))
      return;

    if (!_activeContext.ReplayHitMarginLimitApplied)
      _activeContext.OriginalHitMarginLimit = (int)GCS.hitMarginLimit;
    GCS.hitMarginLimit = limit;
    _activeContext.ReplayHitMarginLimitApplied = true;
  }

  private static void RestoreReplayPitch()
  {
    if (_activeContext?.ReplayPitchApplied != true || !_activeContext.OriginalLevelPitchPercent.HasValue)
      return;

    ReplayPitchService.ApplyToEditorLevelData(_activeContext.OriginalLevelPitchPercent.Value);
    _activeContext.ReplayPitchApplied = false;
  }

  private static void RestoreReplayGameInputOffset()
  {
    if (_activeContext?.ReplayGameInputOffsetApplied != true || !_activeContext.OriginalGameInputOffsetMs.HasValue)
      return;

    try
    {
      scrConductor.currentPreset.inputOffset = _activeContext.OriginalGameInputOffsetMs.Value;
    }
    catch (Exception exception)
    {
      Main.Instance?.Log("[Replay/Configuration] Could not restore game input offset. error=" + exception.Message);
    }
    _activeContext.ReplayGameInputOffsetApplied = false;
  }

  private static void RestoreReplayJudgmentDifficulty()
  {
    if (_activeContext?.ReplayJudgmentDifficultyApplied != true || !_activeContext.OriginalJudgmentDifficulty.HasValue)
      return;

    GCS.difficulty = (Difficulty)_activeContext.OriginalJudgmentDifficulty.Value;
    _activeContext.ReplayJudgmentDifficultyApplied = false;
  }

  private static void RestoreReplayHitMarginLimit()
  {
    if (_activeContext?.ReplayHitMarginLimitApplied != true || !_activeContext.OriginalHitMarginLimit.HasValue)
      return;

    GCS.hitMarginLimit = (HitMarginLimit)_activeContext.OriginalHitMarginLimit.Value;
    _activeContext.ReplayHitMarginLimitApplied = false;
  }
}
