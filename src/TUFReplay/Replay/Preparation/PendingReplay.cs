using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Newtonsoft.Json;
using TUFReplay.Microphone.Models;
using TUFReplay.Microphone.Playback;
using TUFReplay.Microphone.Processing;
using TUFReplay.ModApi.Models;
using TUFReplay.Replay.Models;
using TUFReplay.Replay.NativeInput;
using TUFReplay.Replay.Playback;
using TUFReplay.Webcam.Repositories;
using UnityEngine;

namespace TUFReplay.Replay.Preparation;

public static partial class ReplayPlaybackCoordinator
{
  private sealed class PendingReplay
  {
    public readonly string OperationId;
    public readonly StoredReplayRun Run;
    public string PlaybackLevelPath;
    public readonly ReplayMetadata Meta;
    public readonly List<RecordedInput> Inputs;
    public readonly ReplayInputScheduler InputScheduler;
    public readonly List<ReplayHitContext> HitContexts;
    public readonly long TerminalTimeUs;
    public readonly CancellationTokenSource PreparationCancellation = new CancellationTokenSource();
    public double LevelOpenStartedAt;
    public object LevelDataBeforeOpen;
    public bool LevelOpenRequested;
    public bool LevelOpenObservedTransition;
    public bool HasLoadedLevelValidation;
    public object ValidatedLevelData;
    public string ValidatedLevelPath;
    public bool LoadedLevelValidationPassed;
    public string LoadedLevelValidationCode;
    public string LoadedLevelValidationMessage;
    public byte[] ValidatedLoadedGameplayHash;
    public int ValidatedLoadedGameplayHashVersion;
    public bool PathEditingLockApplied;
    public double FocusStableStartedAt;
    public bool StartHoldRequested;
    public double SoundsWaitStartedAt;
    public INativeInputFocusGuard NativeInputFocusGuard;
    public StoredMicrophoneRecording MicrophoneRecording;
    public Pcm16WaveInfo MicrophoneWave;
    public string MicrophoneWarning;
    public int? MicrophoneOffsetMs;
    public bool AllowBackground;
    public bool FailScreenShown;
    public WebcamRecordingLease WebcamLease;
    public string WebcamWarning;
    public StoredRunStates RunStates = StoredRunStates.Empty;

    public PendingReplay(
      string operationId,
      StoredReplayRun run,
      string playbackLevelPath,
      ReplayMetadata meta,
      List<RecordedInput> inputs,
      List<ReplayHitContext> hitContexts,
      long terminalTimeUs
    )
    {
      OperationId = operationId;
      Run = run;
      PlaybackLevelPath = playbackLevelPath;
      Meta = meta;
      Inputs = inputs;
      // The game gets the keys up to the replay's end. Keys pressed on the fail screen would
      // restart the level there; mods still get them through ReplayApi.
      InputScheduler = new ReplayInputScheduler(InputsUntil(inputs, terminalTimeUs));
      HitContexts = hitContexts;
      TerminalTimeUs = terminalTimeUs;
    }

    private static List<RecordedInput> InputsUntil(List<RecordedInput> inputs, long endTimeUs)
    {
      for (int i = 0; i < inputs.Count; i++)
        if (inputs[i].TimeUs > endTimeUs)
          return inputs.FindAll(input => input.TimeUs <= endTimeUs);
      return inputs;
    }

    public void TransferMicrophoneOwnership()
    {
      MicrophoneRecording = null;
      MicrophoneWave = null;
    }

    public void CleanupPreparedMicrophone()
    {
      string path = MicrophoneRecording?.FilePath;
      MicrophoneRecording = null;
      MicrophoneWave = null;
      ReplayMicrophonePlaybackFiles.Delete(path);
    }

    public void CleanupPreparedMedia()
    {
      CleanupPreparedMicrophone();
      WebcamLease?.Dispose();
      WebcamLease = null;
    }
  }

  private sealed class AlwaysReadyFocusGuard : INativeInputFocusGuard
  {
    public static readonly AlwaysReadyFocusGuard Instance = new AlwaysReadyFocusGuard();

    public bool IsStable(out string reason)
    {
      reason = null;
      return true;
    }

    public bool IsForegroundTarget(out string reason) => IsStable(out reason);

    public string Describe() => "calibration-background";
  }

  private sealed class NullNativeInputEmitter : INativeInputEmitter
  {
    public static readonly NullNativeInputEmitter Instance = new NullNativeInputEmitter();

    public bool IsSupported(int key) => true;

    public NativeInputEmitResult EmitBatch(NativeInputEmission[] emissions, int offset, int count) =>
      new NativeInputEmitResult(count);
  }
}
