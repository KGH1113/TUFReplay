using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Newtonsoft.Json;
using TUFReplay.Activity.Charts;
using TUFReplay.Activity.Queries;
using TUFReplay.Activity.Repositories;
using TUFReplay.Composition;
using TUFReplay.Microphone.Models;
using TUFReplay.Microphone.Playback;
using TUFReplay.Microphone.Processing;
using TUFReplay.Microphone.Repositories;
using TUFReplay.ModApi.Playback;
using TUFReplay.ModApi.Repositories;
using TUFReplay.Replay.Compatibility;
using TUFReplay.Replay.Levels;
using TUFReplay.Replay.Models;
using TUFReplay.Replay.NativeInput;
using TUFReplay.Replay.Playback;
using TUFReplay.Replay.Seeking.Timeline;
using TUFReplay.Replay.Sessions;
using TUFReplay.Replay.Timeline;
using TUFReplay.Shared.Compatibility;
using TUFReplay.Shared.Game;
using TUFReplay.Shared.NativeInput;
using TUFReplay.Shared.Unity;
using TUFReplay.Webcam.Playback;
using UnityEngine;

namespace TUFReplay.Replay.Preparation;

public static partial class ReplayPlaybackCoordinator
{
  private static void QueueRecordedMediaPreparation(PendingReplay operation)
  {
    ThreadPool.QueueUserWorkItem(_ =>
    {
      LoadRunStates(operation);
      string path = ReplayMicrophonePlaybackFiles.ForOperation(operation.OperationId);
      try
      {
        StoredMicrophoneRecording recording = MicrophoneRecordingRepository.CopyForPlayback(
          operation.Run.Id,
          path,
          operation.PreparationCancellation.Token
        );
        if (recording != null)
        {
          Pcm16WaveInfo wave = Pcm16WaveFile.ReadAndValidate(recording);
          operation.PreparationCancellation.Token.ThrowIfCancellationRequested();
          operation.MicrophoneRecording = recording;
          operation.MicrophoneWave = wave;
        }
      }
      catch (OperationCanceledException)
      {
        ReplayMicrophonePlaybackFiles.Delete(path);
        ReplayMicrophonePlaybackFiles.Delete(path + ".copying");
      }
      catch (Exception exception)
      {
        ReplayMicrophonePlaybackFiles.Delete(path);
        ReplayMicrophonePlaybackFiles.Delete(path + ".copying");
        Main.Instance?.Log(
          "[Replay/Microphone] Recording unavailable; replay will continue without it. error=" + exception.Message
        );
        operation.MicrophoneWarning =
          "The microphone recording could not be loaded. The replay will continue without microphone audio.";
      }
      finally
      {
        try
        {
          if (!operation.PreparationCancellation.IsCancellationRequested)
            operation.WebcamLease = FeatureRegistry.WebcamRecording?.Store?.Acquire(operation.Run.Id);
        }
        catch (Exception exception)
        {
          Main.Instance?.Log("[Replay/Camera] Video unavailable. error=" + exception.Message);
          operation.WebcamWarning = "The camera video could not be loaded. The replay will continue without it.";
        }
        UnityMainThread.Post(() => BeginOnMainThread(operation));
      }
    });
  }

  private static void LoadRunStates(PendingReplay operation)
  {
    try
    {
      operation.RunStates = RunStateRepository.Load(operation.Run.Id);
    }
    catch (Exception exception)
    {
      // Mods then see the run as one without saved state; the replay itself still plays.
      Main.Instance?.Log("[Replay/RunState] Saved mod states unavailable. error=" + exception.Message);
    }
  }

  private static void CancelPendingPreparation()
  {
    PendingReplay preparing = _preparingOperation;
    _preparingOperation = null;
    preparing?.PreparationCancellation.Cancel();
  }

  private static void CancelCurrentReplayForReplacement(string replacementOperationId)
  {
    if (!IsCurrent(replacementOperationId))
      return;

    PendingReplay previous = _operation;
    ReplaySessionService.ClearActiveContext();
    previous?.CleanupPreparedMedia();
    _operation = null;
    ClearEditorTransitionState();
    _returnRequested = false;
    _forcedFail = false;
  }

  private static bool TryPrepare(
    string operationId,
    string runId,
    string requestedLevelPath,
    out PendingReplay pending,
    out string errorCode,
    out string errorMessage
  )
  {
    pending = null;
    errorCode = null;
    errorMessage = null;

    StoredReplayRun run = RunRepository.GetReplayRun(runId);
    if (run == null)
      return Error("run_not_found", "The recorded run was not found.", out errorCode, out errorMessage);
    if (!ValidateReplayArtifact(run, out errorCode, out errorMessage))
      return false;

    string playbackLevelPath = LevelPathIdentity.Canonicalize(
      string.IsNullOrWhiteSpace(requestedLevelPath) ? run.LevelPath : requestedLevelPath
    );
    if (playbackLevelPath == null)
      return Error("level_file_missing", LevelFileAccessValidator.MissingMessage, out errorCode, out errorMessage);

    ReplayMetadata meta;
    try
    {
      meta = JsonConvert.DeserializeObject<ReplayMetadata>(run.MetaJson ?? "{}");
    }
    catch
    {
      return Error("metadata_parse_failed", "Replay metadata could not be parsed.", out errorCode, out errorMessage);
    }

    if (meta?.gameplayStartSongPosition == null)
      return Error(
        "timing_metadata_missing",
        "Replay gameplay timing metadata is missing.",
        out errorCode,
        out errorMessage
      );
    if (!ValidateNativePlatform(meta, run.InputCsv, out errorCode, out errorMessage))
      return false;

    List<RecordedInput> parsedInputs;
    try
    {
      parsedInputs = ReplayInputParser.Parse(run.InputCsv);
    }
    catch (InvalidDataException)
    {
      return Error("input_payload_invalid", "Replay input data is malformed.", out errorCode, out errorMessage);
    }

    List<ReplayHitContext> hitContexts;
    try
    {
      hitContexts = ReplayHitContextParser.Parse(run.HitContextCsv);
    }
    catch (InvalidDataException)
    {
      return Error(
        "hit_context_payload_invalid",
        "Replay judgment data is malformed.",
        out errorCode,
        out errorMessage
      );
    }
    List<RecordedInput> inputs = NativeInputKeyCodeMapper.NormalizeForPlayback(parsedInputs, meta, out int dropped);
    if (inputs.Count == 0 && hitContexts.Count == 0)
      return Error("payload_empty", "This run has no replay data.", out errorCode, out errorMessage);
    if (dropped > 0)
      Main.Instance?.Log("[Replay] Dropped unmappable cross-platform input keys. count=" + dropped);

    if (run.StartTile < 0)
      return Error("start_tile_negative", "The recorded start tile is invalid.", out errorCode, out errorMessage);
    if (!IsSupportedResult(run.Result))
      return Error("result_unsupported", "This run result cannot be replayed.", out errorCode, out errorMessage);

    // Older runs have no recorded calibration. Keep the current game setting;
    // input-versus-hit timing measures frame processing delay, not calibration.

    long fallbackTerminal = inputs.Count == 0 ? 0L : Math.Max(0L, inputs.Max(input => input.TimeUs));
    long terminalTimeUs = ResolveReplayEndTimeUs(meta, run.Result, fallbackTerminal);
    pending = new PendingReplay(operationId, run, playbackLevelPath, meta, inputs, hitContexts, terminalTimeUs);
    return true;
  }

  // A failed run's replay ends at the death; its later keys were pressed on the fail screen.
  internal static long ResolveReplayEndTimeUs(ReplayMetadata meta, string result, long lastInputTimeUs)
  {
    if (string.Equals(result, "failed", StringComparison.OrdinalIgnoreCase) && meta?.failedTimeUs is long failedTimeUs)
      return Math.Max(0L, failedTimeUs);
    return Math.Max(lastInputTimeUs, meta?.terminalTimeUs ?? lastInputTimeUs);
  }

  // A failed run records its fail screen until the retry or editor return. The replay keeps
  // the camera, microphone and mod keys going there until that time; older records have none.
  internal static long? ResolveFailScreenEndTimeUs(ReplayMetadata meta, string result) =>
    string.Equals(result, "failed", StringComparison.OrdinalIgnoreCase)
    && meta?.failedTimeUs is long failedTimeUs
    && meta.terminalTimeUs is long terminalTimeUs
    && terminalTimeUs > failedTimeUs
      ? terminalTimeUs
      : null;

  internal static bool ValidateReplayArtifact(StoredReplayRun run, out string errorCode, out string errorMessage)
  {
    errorCode = null;
    errorMessage = null;
    if (!string.IsNullOrWhiteSpace(run?.ReplayUnavailableReason))
      return Error(
        run.ReplayUnavailableReason,
        "This run does not contain a playable replay for the current engine.",
        out errorCode,
        out errorMessage
      );
    if (run?.InputCsv == null || run.HitContextCsv == null || run.MetaJson == null)
      return Error(
        ReplayUnavailableReasons.PayloadMissing,
        "Replay payload data is missing.",
        out errorCode,
        out errorMessage
      );
    if (!string.Equals(run.EngineId, ReplayFormat.EngineId, StringComparison.Ordinal))
      return Error(
        ReplayUnavailableReasons.UnsupportedEngine,
        "This replay uses an unsupported engine.",
        out errorCode,
        out errorMessage
      );
    if (run.FormatVersion != ReplayFormat.FormatVersion)
      return Error(
        ReplayUnavailableReasons.UnsupportedFormat,
        "This replay uses an unsupported format.",
        out errorCode,
        out errorMessage
      );
    return true;
  }

  private static void BeginOnMainThread(PendingReplay operation)
  {
    if (!IsCurrent(operation.OperationId) || operation.PreparationCancellation.IsCancellationRequested)
    {
      operation.CleanupPreparedMedia();
      return;
    }

    lock (CommandGate)
    {
      if (ReferenceEquals(_preparingOperation, operation))
        _preparingOperation = null;
    }

    if (
      !ReplayLevelHashValidator.ValidateTarget(
        operation.Run,
        operation.PlaybackLevelPath,
        out string canonicalPath,
        out string validationCode,
        out string validationMessage
      )
    )
    {
      operation.CleanupPreparedMedia();
      SetError(operation.OperationId, operation.Run.Id, validationCode, validationMessage);
      return;
    }
    operation.PlaybackLevelPath = canonicalPath;

    ReplaySessionService.ClearActiveContext();
    _operation = operation;
    _returnRequested = false;
    ClearEditorTransitionState();
    _forcedFail = false;

    if (scnEditor.instance != null && scnEditor.instance.playMode)
    {
      BeginEditorTransition();
      return;
    }

    PrepareLevel(operation);
  }

  private static void PrepareLevel(PendingReplay operation)
  {
    if (!IsCurrent(operation.OperationId))
      return;

    if (IsExpectedLevelReady(operation))
    {
      ReplayLevelOpenService.ReleaseHeldBlack();
      WaitForFocusOrStart(operation);
      return;
    }

    operation.LevelOpenStartedAt = Time.realtimeSinceStartupAsDouble;
    operation.LevelDataBeforeOpen = scnEditor.instance?.levelData;
    operation.LevelOpenRequested = true;
    operation.LevelOpenObservedTransition = false;
    operation.HasLoadedLevelValidation = false;
    operation.ValidatedLevelData = null;
    operation.ValidatedLevelPath = null;
    operation.LoadedLevelValidationPassed = false;
    operation.LoadedLevelValidationCode = null;
    operation.LoadedLevelValidationMessage = null;
    operation.ValidatedLoadedGameplayHash = null;
    operation.ValidatedLoadedGameplayHashVersion = 0;
    SetOperationState(operation, ReplayPlaybackStates.OpeningLevel, "Opening recorded level in ADOFAI.");
    ReplayLevelOpenService.OpenEditor(operation.PlaybackLevelPath);
  }

  private static void WaitForFocusOrStart(PendingReplay operation)
  {
    if (!operation.PathEditingLockApplied)
    {
      scnEditor.instance.LockPathEditing(true);
      operation.PathEditingLockApplied = true;
    }

    if (operation.AllowBackground)
    {
      operation.NativeInputFocusGuard = AlwaysReadyFocusGuard.Instance;
      StartReplay(operation);
      return;
    }
    if (operation.NativeInputFocusGuard == null)
      operation.NativeInputFocusGuard = NativeInputFocusGuardFactory.Create();

    // The timeline is baked before the wait for focus, behind a still of the editor; see
    // ReplayStartHold.
    if (!operation.StartHoldRequested)
    {
      if (operation.SoundsWaitStartedAt <= 0d)
        operation.SoundsWaitStartedAt = Time.realtimeSinceStartupAsDouble;
      // A sound that never loads must not keep the replay from starting.
      bool soundsReady = ReplayStartHold.LevelSoundsReady();
      double waited = Time.realtimeSinceStartupAsDouble - operation.SoundsWaitStartedAt;
      if (!soundsReady && waited < SoundsWaitTimeoutSeconds)
        return;
      operation.StartHoldRequested = true;
      SetOperationState(operation, ReplayPlaybackStates.Starting, "Preparing the replay timeline.");
      ReplayStartHold.Begin(() =>
      {
        StartReplay(operation);
        return IsCurrent(operation.OperationId)
          && GetStatus().State == ReplayPlaybackStates.Starting
          && ReplaySessionService.HasActiveContext;
      });
      return;
    }
    if (ReplayStartHold.Active && !ReplayStartHold.Ready)
    {
      UpdateFocusStability(operation);
      return;
    }

    if (!UpdateFocusStability(operation))
    {
      if (GetStatus().State != ReplayPlaybackStates.WaitingForFocus)
      {
        SetOperationState(operation, ReplayPlaybackStates.WaitingForFocus, "Focus ADOFAI to start replay.");
        ReplayStartHold.ShowWaitingForFocus();
      }
      return;
    }
    if (Time.realtimeSinceStartupAsDouble - operation.FocusStableStartedAt < FocusHandoffDelaySeconds)
      return;

    if (!ReplayStartHold.Ready)
    {
      // The hold could not run; the replay starts the way it did before the timeline bake.
      StartReplay(operation);
      return;
    }
    if (ReplayStartHold.AnnounceRelease())
      return;
    SetOperationState(operation, ReplayPlaybackStates.Starting, "Starting replay.");
    if (!ReplayStartHold.TryRelease(operation.Run.StartTile))
      Fail("replay_start_failed", "ADOFAI did not start the replay level.");
  }

  private const double SoundsWaitTimeoutSeconds = 15d;

  // True while ADOFAI has kept focus; remembers since when.
  private static bool UpdateFocusStability(PendingReplay operation)
  {
    if (!operation.NativeInputFocusGuard.IsStable(out _))
    {
      operation.FocusStableStartedAt = 0d;
      return false;
    }
    if (operation.FocusStableStartedAt <= 0d)
      operation.FocusStableStartedAt = Time.realtimeSinceStartupAsDouble;
    return true;
  }

  private static void StartReplay(PendingReplay operation)
  {
    if (!IsExpectedLevelReady(operation))
    {
      Fail(
        operation.LoadedLevelValidationCode ?? "level_not_ready",
        operation.LoadedLevelValidationMessage ?? "The recorded level is no longer ready."
      );
      return;
    }

    scnEditor editor = scnEditor.instance;
    string loadedLevelPath = LevelPathIdentity.Current();
    if (loadedLevelPath != null)
      operation.PlaybackLevelPath = loadedLevelPath;

    if (operation.Run.StartTile >= editor.floors.Count)
    {
      Fail("start_tile_out_of_range", "The recorded start tile is outside the current chart.");
      return;
    }

    ReplayInputScheduler scheduler = operation.InputScheduler;
    INativeInputFocusGuard focusGuard =
      operation.NativeInputFocusGuard
      ?? throw new InvalidOperationException("Native input focus guard is unavailable.");
    IReplayMicrophonePlayer microphonePlayer = null;
    if (operation.MicrophoneRecording != null && operation.MicrophoneWave != null)
    {
      try
      {
        TUFReplaySetting settings = TUFReplay.Shared.Settings.TUFReplaySettingStore.Current;
        microphonePlayer = new ReplayMicrophonePlayer(
          operation.MicrophoneRecording,
          operation.MicrophoneWave,
          operation.MicrophoneOffsetMs ?? settings?.MicrophoneOffsetMs ?? 0,
          MicrophoneVolumeService.Current
        );
        operation.TransferMicrophoneOwnership();
      }
      catch (Exception exception)
      {
        operation.CleanupPreparedMicrophone();
        Main.Instance?.Log(
          "[Replay/Microphone] Playback initialization failed; replay will continue without it. error="
            + exception.Message
        );
        operation.MicrophoneWarning =
          "The microphone recording could not be played. The replay will continue without microphone audio.";
      }
    }

    IReplayWebcamPlayer webcamPlayer = null;
    if (operation.WebcamLease != null)
    {
      try
      {
        webcamPlayer = WebcamReplayPlayers.Create(operation.WebcamLease);
        operation.WebcamLease = null;
      }
      catch (Exception exception)
      {
        operation.WebcamLease?.Dispose();
        operation.WebcamLease = null;
        Main.Instance?.Log("[Replay/Camera] Video initialization failed. error=" + exception.Message);
        operation.WebcamWarning = "The camera video could not be played. The replay will continue without it.";
      }
    }
    // Under the start hold the preparation notification shows the timeline progress instead.
    if (!ReplayStartHold.Active)
      HidePreparationNotice();
    if (!string.IsNullOrEmpty(operation.MicrophoneWarning))
      ReplayTimelineHud.ShowNotificationToast("Microphone audio unavailable", operation.MicrophoneWarning);
    if (!string.IsNullOrEmpty(operation.WebcamWarning))
      ReplayTimelineHud.ShowNotificationToast("Camera video unavailable", operation.WebcamWarning);

    ActiveReplayContext context = new ActiveReplayContext
    {
      OperationId = operation.OperationId,
      RunId = operation.Run.Id,
      LevelPath = operation.PlaybackLevelPath,
      GameplayHash = (byte[])operation.ValidatedLoadedGameplayHash.Clone(),
      GameplayHashVersion = operation.ValidatedLoadedGameplayHashVersion,
      Result = operation.Run.Result,
      TufLevelId = operation.Run.TufLevelId,
      StartTile = operation.Run.StartTile,
      JudgmentDifficulty = operation.Run.JudgmentDifficulty,
      NoFailMode = operation.Run.NoFailMode,
      TerminalTimeUs = operation.TerminalTimeUs,
      Inputs = operation.Inputs,
      HitContexts = operation.HitContexts,
      NativeInputScheduler = scheduler,
      NativeInputPlayer = new ReplayNativeInputPlayer(
        scheduler,
        operation.AllowBackground ? NullNativeInputEmitter.Instance : NativeInputEmitterFactory.Create(focusGuard),
        focusGuard
      ),
      HitContextPlayer = new ReplayHitContextPlayer(
        operation.HitContexts,
        AdofaiRuntimeCompatibility.ParseJudgmentSystem(operation.Meta?.judgmentSystem),
        operation.Run.StartTile
      ),
      MicrophonePlayer = microphonePlayer,
      WebcamPlayer = webcamPlayer,
      Meta = operation.Meta,
    };

    // Element checks its rule when editor.Play() below starts the level.
    ElementAttempts.EnsureRegistered();
    ReplaySessionService.InstallActiveContext(context);
    // Mods restore the state saved with this run before the level starts.
    context.RunStates = ReplaySessions.Begin(operation.Run.Id, render: null, operation.RunStates);
    // Mods also get the recorded keys through ReplayApi, beside the OS input the replay sends.
    context.KeyFeed = new ReplayKeyFeed(operation.Inputs);
    ReplaySessionService.ApplyReplayNoFailNow();
    ReplaySessionService.ApplyReplayGameInputOffsetNow();
    ReplaySessionService.ApplyReplayPitchNow();
    ReplaySessionService.ApplyReplayJudgmentDifficultyNow();
    ReplaySessionService.ApplyReplayHitMarginLimitNow();
    editor.SelectFloor(editor.floors[operation.Run.StartTile]);
    SetOperationState(operation, ReplayPlaybackStates.Starting, "Starting replay.");
    lock (Gate)
      _allowEditorPlay = true;
    try
    {
      // The recorded speed, not the keys held now: the music, the "(0.75x)" after the level
      // name, and the microphone, camera and key timing all follow it.
      EditorPlaySpeed.Play(editor, RecordedSpeedMultiplier.From(operation.Meta));
    }
    finally
    {
      lock (Gate)
        _allowEditorPlay = false;
    }
  }

  private static bool ValidateNativePlatform(
    ReplayMetadata meta,
    byte[] inputCsv,
    out string errorCode,
    out string errorMessage
  )
  {
    errorCode = null;
    errorMessage = null;
    if (inputCsv == null || inputCsv.Length == 0)
      return true;
    if (
      meta == null
      || !string.Equals(meta.inputKeySpace, NativeInputKeyCodeMapper.NativeKeySpace, StringComparison.OrdinalIgnoreCase)
      || string.IsNullOrWhiteSpace(meta.inputNativePlatform)
      || string.IsNullOrWhiteSpace(meta.inputCapture)
    )
      return Error(
        "native_input_metadata_missing",
        "Replay native input metadata is missing.",
        out errorCode,
        out errorMessage
      );

    string current = CurrentPlatform();
    if (current == "unsupported")
      return Error(
        "native_input_unsupported",
        "Native replay input is not supported on this platform.",
        out errorCode,
        out errorMessage
      );
    return true;
  }

  private static string CurrentPlatform()
  {
    if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
      return "macos";
    if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
      return "windows";
    if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
      return "linux";
    return "unsupported";
  }

  private static bool IsSupportedResult(string result)
  {
    return string.Equals(result, "cleared", StringComparison.OrdinalIgnoreCase)
      || string.Equals(result, "failed", StringComparison.OrdinalIgnoreCase)
      || string.Equals(result, "aborted", StringComparison.OrdinalIgnoreCase);
  }

  private static bool Error(string code, string message, out string errorCode, out string errorMessage)
  {
    errorCode = code;
    errorMessage = message;
    return false;
  }
}
