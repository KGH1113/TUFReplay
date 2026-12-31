using System;
using System.Collections.Generic;
using System.Diagnostics;
using TUFReplay.Activity.Charts;
using TUFReplay.Activity.Models;
using TUFReplay.Recording.Input;
using TUFReplay.Replay.Models;
using TUFReplay.Shared.Compatibility;
using TUFReplay.Shared.Timing;

namespace TUFReplay.Recording.Sessions;

public class RecordingSession
{
  private readonly object _lock = new object();
  private readonly List<NativeInputTransition> _pendingNativeInputs = new List<NativeInputTransition>();
  private InputTimelineAnchor? _previousInputAnchor;
  private bool _gameplayStateReached;
  private long _gameplayStateCaptureTicks;
  private bool _gameplayTimelineWasAdvancing;

  // After a clear or a death, the timeline follows real time from that point.
  private double? _gameplayEndUnscaledTime;
  private CaptureTimelineAnchor? _captureBoundary;
  private bool _completed;

  // Set when X-Accuracy and judgment counts were read before the run is saved; see CaptureFinalJudgments.
  private bool _finalJudgmentsCaptured;
  private readonly RecordingTimeline _timeline = new RecordingTimeline();

  public bool IsRecording { get; private set; }
  public bool IsCapturingInput { get; private set; }
  public int? TufLevelId { get; private set; }
  public RecordedRunPayload Data { get; private set; } = new RecordedRunPayload();
  public int InputCount
  {
    get
    {
      lock (_lock)
        return Data.Inputs.Count;
    }
  }
  public int HitContextCount
  {
    get
    {
      lock (_lock)
        return Data.HitContexts.Count;
    }
  }
  public bool HasRecordableData
  {
    get
    {
      lock (_lock)
        return Data.Inputs.Count > 0 || Data.HitContexts.Count > 0;
    }
  }

  public void Start(int? tufLevelId, bool autoRecord, GameplayChartHashes gameplayHashes = null)
  {
    lock (_lock)
    {
      _completed = false;
      _finalJudgmentsCaptured = false;
      TufLevelId = tufLevelId;
      IsRecording = autoRecord;
      IsCapturingInput = false;
      Data = new RecordedRunPayload
      {
        TufLevelId = tufLevelId,
        StartedAtUtc = DateTime.UtcNow.ToString("O"),
        NoFailMode = IsNoFailModeActive(),
        GameInputOffsetMs = GetCurrentGameInputOffsetMs(),
        JudgmentSystem = AdofaiRuntimeCompatibility.CaptureJudgmentSystem(),
        GameplayHash = gameplayHashes?.V4 == null ? null : (byte[])gameplayHashes.V4.Clone(),
        GameplayHashVersion = gameplayHashes?.V4 == null ? null : GameplayChartHash.Version,
        GameplayHashV5 = gameplayHashes?.V5 == null ? null : (byte[])gameplayHashes.V5.Clone(),
      };
      RefreshPitchLocked();
      _pendingNativeInputs.Clear();
      _previousInputAnchor = null;
      _gameplayStateReached = false;
      _gameplayStateCaptureTicks = 0L;
      _gameplayTimelineWasAdvancing = false;
      _gameplayEndUnscaledTime = null;
      _captureBoundary = null;
      _timeline.Reset();
    }

    RecordInputTracker.Reset();
  }

  public void Stop()
  {
    bool stopInputCapture;
    lock (_lock)
    {
      if (!IsRecording)
        return;
      stopInputCapture = IsCapturingInput;
    }
    if (stopInputCapture)
      StopInputCapture("session_stop");

    lock (_lock)
    {
      if (!IsRecording)
        return;

      IsRecording = false;
      IsCapturingInput = false;
      RefreshPitchLocked();
      FlushPendingNativeInputsLocked();
      MarkTerminalLocked(finalizing: true);
    }

    RecordInputTracker.CopyDiagnosticsTo(Data);
    RecordInputTracker.Reset();
  }

  public void StartInputCapture()
  {
    lock (_lock)
    {
      if (!IsRecording || IsCapturingInput)
        return;
      IsCapturingInput = true;
      RefreshNoFailModeLocked();
      RefreshPitchLocked();
    }

    RecordInputTracker.StartCapture();
    lock (_lock)
      Data.InputCapture = RecordInputTracker.CaptureMode;
  }

  public void MarkGameplayStarted(bool timelineWasAdvancing)
  {
    lock (_lock)
    {
      if (!IsRecording || !IsCapturingInput)
        return;
      RefreshNoFailModeLocked();
      RefreshPitchLocked();
      if (!Data.JudgmentDifficulty.HasValue)
        Data.JudgmentDifficulty = GetCurrentJudgmentDifficulty();
      if (Data.HitMarginLimit == null)
        Data.HitMarginLimit = GetCurrentHitMarginLimit();
      Data.GameInputOffsetMs = GetCurrentGameInputOffsetMs() ?? Data.GameInputOffsetMs;
      if (!_gameplayStateReached)
      {
        _gameplayStateReached = true;
        _gameplayStateCaptureTicks = Stopwatch.GetTimestamp();
        _gameplayTimelineWasAdvancing = timelineWasAdvancing;
      }
    }
  }

  public void MarkWonReached()
  {
    lock (_lock)
    {
      if (!IsRecording || GameplayEndTimeUsLocked().HasValue)
        return;
      Data.WonTimeUs = EndGameplayTimelineLocked("won");
    }
  }

  // Input keeps recording on the fail screen until editor return or retry.
  public void MarkFailed()
  {
    lock (_lock)
    {
      if (!IsRecording || GameplayEndTimeUsLocked().HasValue || Data.TerminalTimeUs.HasValue)
        return;
      Data.FailedTimeUs = EndGameplayTimelineLocked("fail");
      // The attempt ended at the death; the fail screen after it is not play time.
      Data.EndedAtUtc = DateTime.UtcNow.ToString("O");
    }
  }

  private long EndGameplayTimelineLocked(string reason)
  {
    long captureTicks = Stopwatch.GetTimestamp();
    double songPosition = RecordingClock.CurrentSongPosition();
    ObserveInputAnchorLocked(
      captureTicks,
      songPosition,
      EffectiveTimelineRateLocked(),
      ready: true,
      forceSegmentBreak: false
    );
    long timeUs = _timeline.RecordBoundary(ToRecordTimeUs(songPosition));
    _gameplayEndUnscaledTime = RecordingClock.CurrentUnscaledTime();
    _captureBoundary = new CaptureTimelineAnchor(captureTicks, timeUs, 1d);
    _previousInputAnchor = new InputTimelineAnchor(captureTicks, timeUs, 1d);
    Data.InputDiscontinuities++;
    Data.InputLastDiscontinuity = reason;
    return timeUs;
  }

  private long? GameplayEndTimeUsLocked() => Data.WonTimeUs ?? Data.FailedTimeUs;

  // Media may finish long after the last hit. Keep the exact boundary used by
  // native input, even when no conductor update ran before the first death.
  internal CaptureTimelineAnchor? CaptureBoundary(bool hasGameplayAnchor)
  {
    lock (_lock)
      return hasGameplayAnchor && !GameplayEndTimeUsLocked().HasValue ? null : _captureBoundary;
  }

  public void MarkTerminal()
  {
    lock (_lock)
    {
      if (!IsRecording)
        return;
      MarkTerminalLocked();
    }
  }

  public void StopInputCapture(string reason)
  {
    lock (_lock)
    {
      if (!IsCapturingInput)
        return;
      IsCapturingInput = false;
    }

    RecordInputTracker.StopCapture(this);
    lock (_lock)
      FlushPendingNativeInputsLocked();
    lock (_lock)
      RecordInputTracker.CopyDiagnosticsTo(Data);
  }

  public void AddInputAtCurrentTime(int key, RecordInputFlags flags)
  {
    lock (_lock)
    {
      if (!IsRecording || _completed)
        return;

      if (!Data.GameplayStartSongPosition.HasValue)
      {
        _pendingNativeInputs.Add(
          new NativeInputTransition(
            Stopwatch.GetTimestamp(),
            0L,
            key,
            (flags & RecordInputFlags.Down) != 0,
            (flags & RecordInputFlags.ExtendedKey) != 0
          )
        );
        return;
      }

      AddInputLocked(CurrentTimelineTimeUsLocked(), key, flags);
    }
  }

  internal int AddInputBatch(ReadOnlySpan<NativeInputTransition> inputs)
  {
    if (inputs.Length == 0)
      return 0;

    lock (_lock)
    {
      if (!IsRecording || _completed)
        return 0;

      for (int i = 0; i < inputs.Length; i++)
        _pendingNativeInputs.Add(inputs[i]);

      Data.InputPendingMax = Math.Max(Data.InputPendingMax, _pendingNativeInputs.Count);

      return inputs.Length;
    }
  }

  internal void ObserveInputAnchor(
    long prefixCaptureTicks,
    long postfixCaptureTicks,
    double songPosition,
    double timelineRate,
    bool ready
  )
  {
    lock (_lock)
    {
      if (!IsRecording || !IsCapturingInput || _completed)
        return;

      long durationTicks = Math.Max(0L, postfixCaptureTicks - prefixCaptureTicks);
      long durationUs = CaptureTicksToMicroseconds(durationTicks);
      Data.InputAnchorMaxDurationUs = Math.Max(Data.InputAnchorMaxDurationUs, durationUs);
      long captureTicks = prefixCaptureTicks + durationTicks / 2L;
      ObserveInputAnchorLocked(captureTicks, songPosition, timelineRate, ready, forceSegmentBreak: false);
    }
  }

  // EnhancedCountdown enters PlayerControl with the timeline frozen and releases
  // it on the first input; the time spent waiting is not part of the replay.
  internal bool GameplayStartedFrozen
  {
    get
    {
      lock (_lock)
        return _gameplayStateReached && !_gameplayTimelineWasAdvancing;
    }
  }

  internal bool TryGetInputTimelineAnchor(out long captureTicks, out long timelineUs, out double rate)
  {
    lock (_lock)
    {
      InputTimelineAnchor anchor = _previousInputAnchor.GetValueOrDefault();
      captureTicks = anchor.CaptureTicks;
      timelineUs = anchor.TimeUs;
      rate = anchor.Rate;
      return IsRecording && IsCapturingInput && _previousInputAnchor.HasValue && !GameplayEndTimeUsLocked().HasValue;
    }
  }

  internal void BreakInputTimeline(string reason)
  {
    lock (_lock)
    {
      if (_previousInputAnchor.HasValue)
      {
        FlushPendingNativeInputsLocked();
        _previousInputAnchor = null;
        Data.InputDiscontinuities++;
        Data.InputLastDiscontinuity = reason;
      }
    }
  }

  /// <summary>
  /// The run's timeline now, for events other mods add (ReplayEventStore.AddEvent): the same
  /// clock as hits, never before the last recorded input or hit. Call on the main thread.
  /// </summary>
  internal long CurrentModEventTimeUs()
  {
    lock (_lock)
      return Math.Max(0L, _timeline.Clamp(CurrentTimelineTimeUsLocked()));
  }

  public void AddHitContext(RecordedHitContext hitContext)
  {
    lock (_lock)
    {
      if (!IsRecording || _completed)
        return;
      hitContext.TimeUs = _timeline.RecordHit(CurrentTimelineTimeUsLocked());
      RefreshNoFailModeLocked();
      Data.HitContexts.Add(hitContext);
    }
  }

  public void RemoveLastHitContext()
  {
    lock (_lock)
    {
      if (!IsRecording || _completed || Data.HitContexts.Count == 0)
        return;
      Data.HitContexts.RemoveAt(Data.HitContexts.Count - 1);
    }
  }

  public void SetLastHitContextMargin(int hitMargin)
  {
    lock (_lock)
    {
      if (!IsRecording || _completed || Data.HitContexts.Count == 0)
        return;

      int index = Data.HitContexts.Count - 1;
      RecordedHitContext context = Data.HitContexts[index];
      context.ResolvedHitMargin = hitMargin;
      Data.HitContexts[index] = context;
    }
  }

  /// <summary>
  /// Reads X-Accuracy and judgment counts now, and the saved run keeps them. A failed run is saved
  /// after the fail screen, and a retry from it reaches the save only after ADOFAI has reset its
  /// margin tracker for the next attempt. Calling it again replaces the values.
  /// </summary>
  public void CaptureFinalJudgments()
  {
    lock (_lock)
    {
      if (!IsRecording || _completed)
        return;
      CaptureJudgmentsLocked();
      _finalJudgmentsCaptured = true;
    }
  }

  private void CaptureJudgmentsLocked()
  {
    Data.XAccuracy = GetXAccuracy();
    CaptureJudgmentStats(Data);
  }

  public RunRecord CompleteRunRecord(RunRecord run, int? lastTile, string result)
  {
    RecordedRunPayload completed = CompleteRunPayload(run, lastTile, result);
    return completed == null ? null : RecordingPayloadBuilder.Apply(run, completed);
  }

  public RecordedRunPayload CompleteRunPayload(RunRecord run, int? lastTile, string result)
  {
    lock (_lock)
    {
      if (run == null)
        return null;

      FlushPendingNativeInputsLocked();
      RefreshNoFailModeLocked();
      RefreshPitchLocked();
      if (!_finalJudgmentsCaptured)
        CaptureJudgmentsLocked();
      MarkTerminalLocked(finalizing: true);

      run.EndedAtUtc = Data.EndedAtUtc ?? DateTime.UtcNow.ToString("O");
      run.LastTile = lastTile;
      run.Result = result ?? "unknown";
      run.InputCount = Data.Inputs.Count;
      run.HitContextCount = Data.HitContexts.Count;
      _completed = true;
      return Data.CompletedSnapshot();
    }
  }

  /// <summary>
  /// The run as it is the moment it is cleared or failed, saved before its clear or fail screen.
  /// Fills <paramref name="row"/> like <see cref="CompleteRunPayload"/> but keeps recording: the
  /// lists are copied, and the end time is now. X-Accuracy and judgments are final from here.
  /// </summary>
  public RecordedRunPayload SnapshotEndedRun(RunRecord row, int? lastTile, string result)
  {
    lock (_lock)
    {
      if (row == null || !IsRecording || _completed)
        return null;

      RefreshNoFailModeLocked();
      RefreshPitchLocked();
      if (!_finalJudgmentsCaptured)
      {
        CaptureJudgmentsLocked();
        _finalJudgmentsCaptured = true;
      }

      RecordedRunPayload ended = Data.CompletedSnapshot();
      ended.Inputs = new List<RecordedInput>(Data.Inputs);
      ended.HitContexts = new List<RecordedHitContext>(Data.HitContexts);
      // A capture failure so far must keep this row from saving an incomplete replay.
      RecordInputTracker.CopyDiagnosticsTo(ended);
      ended.TerminalTimeUs = Data.TerminalTimeUs ?? CurrentTimelineTimeUsLocked();
      ended.EndedAtUtc = Data.EndedAtUtc ?? DateTime.UtcNow.ToString("O");

      row.EndedAtUtc = ended.EndedAtUtc;
      row.LastTile = lastTile;
      row.Result = result ?? "unknown";
      row.InputCount = ended.Inputs.Count;
      row.HitContextCount = ended.HitContexts.Count;
      return ended;
    }
  }

  public int GetLastReachedTile()
  {
    lock (_lock)
    {
      if (Data.HitContexts.Count > 0)
      {
        return Math.Max(0, Data.HitContexts[Data.HitContexts.Count - 1].CurrentFloorID);
      }
    }

    return GetCurrentTile();
  }

  public static int GetLevelTileCount()
  {
    try
    {
      if (ADOBase.lm?.listFloors != null)
        return ADOBase.lm.listFloors.Count;
    }
    catch
    {
      // Best-effort telemetry; run recording still works with a zero tile count.
    }

    return 0;
  }

  public static int GetCurrentTile()
  {
    try
    {
      if (ADOBase.controller?.currFloor != null)
        return Math.Max(0, ADOBase.controller.currFloor.seqID);
      if (scrController.instance?.currFloor != null)
        return Math.Max(0, scrController.instance.currFloor.seqID);
    }
    catch
    {
      // Best-effort telemetry; callers have safe fallbacks.
    }

    return 0;
  }

  private static bool IsNoFailModeActive()
  {
    try
    {
      return GCS.useNoFail || (ADOBase.controller != null && ADOBase.controller.noFail);
    }
    catch
    {
      return false;
    }
  }

  private static int? GetCurrentGameInputOffsetMs()
  {
    try
    {
      return scrConductor.currentPreset.inputOffset;
    }
    catch
    {
      return null;
    }
  }

  private void RefreshNoFailModeLocked()
  {
    Data.NoFailMode = Data.NoFailMode || IsNoFailModeActive();
  }

  private void RefreshPitchLocked()
  {
    Data.LevelPitchPercent = GetLevelPitchPercent();
    Data.PitchSpeedMultiplier = GetPitchSpeedMultiplier();
    Data.EffectivePitch = GetEffectivePitch();
    Data.PitchSource = Data.EffectivePitch.HasValue ? "runtime-conductor" : "runtime-level-data";
  }

  private static int? GetLevelPitchPercent()
  {
    try
    {
      if (ADOBase.isLevelEditor && ADOBase.editor != null)
      {
        return ADOBase.editor.levelData?.pitch;
      }

      return ADOBase.customLevel?.levelData?.pitch;
    }
    catch
    {
      return null;
    }
  }

  private static float? GetPitchSpeedMultiplier()
  {
    try
    {
      if (ADOBase.isLevelEditor && ADOBase.editor != null)
      {
        return ADOBase.editor.playbackSpeed;
      }

      // The conductor applies it outside speed trials too: practice mode plays slower with it.
      return ADOBase.isScnGame ? GCS.currentSpeedTrial : 1f;
    }
    catch
    {
      return null;
    }
  }

  private static float? GetEffectivePitch()
  {
    try
    {
      if (ADOBase.conductor == null || ADOBase.conductor.song == null)
        return null;
      return ADOBase.conductor.song.pitch;
    }
    catch
    {
      return null;
    }
  }

  private static float? GetXAccuracy()
  {
    try
    {
      float value = ADOBase.controller?.playerOne?.marginTracker?.percentXAcc ?? float.NaN;
      if (float.IsNaN(value) || float.IsInfinity(value))
        return null;
      return Math.Max(0f, Math.Min(1f, value));
    }
    catch
    {
      return null;
    }
  }

  private static void CaptureJudgmentStats(RecordedRunPayload data)
  {
    try
    {
      scrMarginTracker tracker = ADOBase.controller?.playerOne?.marginTracker;
      if (tracker == null)
        return;

      int[] hits = tracker.hitMarginsCount;
      if (hits == null)
        return;

      RunJudgmentSystem judgmentSystem = data.JudgmentSystem;
      int auto = AdofaiRuntimeCompatibility.ReadHitCount(hits, "Auto");
      int perfectMinus = AdofaiRuntimeCompatibility.ReadHitCount(hits, "PerfectMinus");
      int xPerfect = AdofaiRuntimeCompatibility.ReadHitCount(hits, "XPerfect");
      int perfectPlus = AdofaiRuntimeCompatibility.ReadHitCount(hits, "PerfectPlus");

      data.JudgmentCounts = new JudgmentCounts
      {
        Overload = AdofaiRuntimeCompatibility.ReadHitCount(hits, "FailOverload"),
        TooEarly = AdofaiRuntimeCompatibility.ReadHitCount(hits, "TooEarly"),
        Early = AdofaiRuntimeCompatibility.ReadHitCount(hits, "VeryEarly"),
        EarlyPerfect = AdofaiRuntimeCompatibility.ReadHitCount(hits, "EarlyPerfect"),
        Perfect =
          judgmentSystem == RunJudgmentSystem.Legacy ? AdofaiRuntimeCompatibility.ReadHitCount(hits, "Perfect") + auto
          : judgmentSystem == RunJudgmentSystem.ModernClassic ? perfectMinus + xPerfect + perfectPlus + auto
          : 0,
        PerfectMinus = judgmentSystem == RunJudgmentSystem.ModernCompetitive ? perfectMinus : 0,
        XPerfect = judgmentSystem == RunJudgmentSystem.ModernCompetitive ? xPerfect + auto : 0,
        PerfectPlus = judgmentSystem == RunJudgmentSystem.ModernCompetitive ? perfectPlus : 0,
        LatePerfect = AdofaiRuntimeCompatibility.ReadHitCount(hits, "LatePerfect"),
        Late = AdofaiRuntimeCompatibility.ReadHitCount(hits, "VeryLate"),
        TooLate = AdofaiRuntimeCompatibility.ReadHitCount(hits, "TooLate"),
        Miss = AdofaiRuntimeCompatibility.ReadHitCount(hits, "FailMiss"),
      };
    }
    catch
    {
      // Judgment telemetry must never interrupt run persistence.
    }
  }

  private static RunJudgmentDifficulty? GetCurrentJudgmentDifficulty()
  {
    try
    {
      int difficulty = (int)GCS.difficulty;
      if (difficulty < (int)RunJudgmentDifficulty.Lenient || difficulty > (int)RunJudgmentDifficulty.Strict)
        return null;
      return (RunJudgmentDifficulty)difficulty;
    }
    catch
    {
      return null;
    }
  }

  private static string GetCurrentHitMarginLimit()
  {
    try
    {
      HitMarginLimit limit = GCS.hitMarginLimit;
      return Enum.IsDefined(typeof(HitMarginLimit), limit) ? limit.ToString() : null;
    }
    catch
    {
      return null;
    }
  }

  private void ObserveInputAnchorLocked(
    long captureTicks,
    double songPosition,
    double timelineRate,
    bool ready,
    bool forceSegmentBreak
  )
  {
    if (
      !ready
      || !_gameplayStateReached
      || captureTicks <= 0
      || !IsFinite(songPosition)
      || !IsFinite(timelineRate)
      || timelineRate <= 0d
    )
    {
      Data.InputInvalidAnchors++;
      return;
    }

    if (_pendingNativeInputs.Count > 0)
    {
      long pendingTicks = Math.Max(0L, captureTicks - _pendingNativeInputs[0].CaptureTimestampTicks);
      Data.InputPendingMaxDurationUs = Math.Max(
        Data.InputPendingMaxDurationUs,
        CaptureTicksToMicroseconds(pendingTicks)
      );
    }

    if (!Data.GameplayStartSongPosition.HasValue)
    {
      Data.GameplayStartSongPosition = CalculateGameplayStartSongPosition(
        songPosition,
        captureTicks,
        _gameplayStateCaptureTicks,
        timelineRate,
        _gameplayTimelineWasAdvancing
      );
    }

    bool realTime = GameplayEndTimeUsLocked().HasValue;
    long timelineUs = realTime ? CurrentTimelineTimeUsLocked() : ToRecordTimeUs(songPosition);
    double effectiveRate = realTime ? 1d : timelineRate;
    InputTimelineAnchor current = new InputTimelineAnchor(captureTicks, timelineUs, effectiveRate);

    bool discontinuity = forceSegmentBreak;
    if (_previousInputAnchor.HasValue)
    {
      InputTimelineAnchor previous = _previousInputAnchor.Value;
      long elapsedUs = CaptureTicksToMicroseconds(current.CaptureTicks - previous.CaptureTicks);
      double expectedUs = elapsedUs * previous.Rate;
      long actualUs = current.TimeUs - previous.TimeUs;
      double toleranceUs = Math.Max(50_000d, Math.Abs(expectedUs) * 0.25d + 2_000d);
      if (
        current.CaptureTicks <= previous.CaptureTicks
        || actualUs < 0L
        || Math.Abs(current.Rate - previous.Rate) > 0.0001d
        || Math.Abs(actualUs - expectedUs) > toleranceUs
      )
      {
        discontinuity = true;
      }
    }

    if (discontinuity)
    {
      Data.InputDiscontinuities++;
      Data.InputLastDiscontinuity = "anchor_residual";
    }

    MapPendingNativeInputsLocked(current, discontinuity);
    _previousInputAnchor = current;
  }

  private static RecordInputFlags ToRecordInputFlags(NativeInputTransition input)
  {
    RecordInputFlags flags = RecordInputFlags.Async;
    if (input.Down)
      flags |= RecordInputFlags.Down;
    if (input.ExtendedKey)
      flags |= RecordInputFlags.ExtendedKey;
    if (input.HeldAtCapture)
      flags |= RecordInputFlags.HeldAtCapture;
    return flags;
  }

  internal static double CalculateGameplayStartSongPosition(
    double songPosition,
    long anchorCaptureTicks,
    long gameplayStateCaptureTicks,
    double timelineRate,
    bool timelineWasAdvancing
  )
  {
    long originTicks = timelineWasAdvancing ? gameplayStateCaptureTicks : anchorCaptureTicks;
    double elapsedSeconds = CaptureTicksToSeconds(anchorCaptureTicks - originTicks);
    return songPosition - elapsedSeconds * timelineRate;
  }

  private long ToRecordTimeUs(double songPosition)
  {
    return RecordingClock.ToRecordTimeUs(songPosition, Data.GameplayStartSongPosition);
  }

  private long CurrentTimelineTimeUsLocked()
  {
    long timeUs;
    long? gameplayEndTimeUs = GameplayEndTimeUsLocked();
    if (gameplayEndTimeUs.HasValue && _gameplayEndUnscaledTime.HasValue)
    {
      timeUs = RecordingClock.ContinueFromUnscaledTime(
        gameplayEndTimeUs.Value,
        _gameplayEndUnscaledTime.Value,
        RecordingClock.CurrentUnscaledTime()
      );
    }
    else
    {
      timeUs = ToRecordTimeUs(RecordingClock.CurrentSongPosition());
    }

    return _timeline.Clamp(timeUs);
  }

  private void MarkTerminalLocked(bool finalizing = false)
  {
    if (Data.TerminalTimeUs.HasValue && !finalizing)
      return;

    // Stopping capture drains native events, and a final hit can finish after a
    // committed terminal. Include those actual events without adding later waiting time.
    long terminalTimeUs = _timeline.RecordTerminal(Data.TerminalTimeUs, CurrentTimelineTimeUsLocked());
    // An aborted run can have no advancing conductor sample. Its committed
    // terminal is a last-resort anchor, never a replacement for a real one.
    _captureBoundary ??= new CaptureTimelineAnchor(
      Stopwatch.GetTimestamp(),
      terminalTimeUs,
      EffectiveTimelineRateLocked()
    );
    if (Data.TerminalTimeUs != terminalTimeUs && !Data.FailedTimeUs.HasValue)
      Data.EndedAtUtc = DateTime.UtcNow.ToString("O");
    Data.TerminalTimeUs = terminalTimeUs;
  }

  private void MapPendingNativeInputsLocked(InputTimelineAnchor current, bool discontinuity)
  {
    int mapped = 0;
    InputTimelineAnchor? previous = discontinuity ? null : _previousInputAnchor;
    while (mapped < _pendingNativeInputs.Count)
    {
      NativeInputTransition input = _pendingNativeInputs[mapped];
      if (input.CaptureTimestampTicks > current.CaptureTicks)
        break;

      long timeUs;
      if (
        previous.HasValue
        && input.CaptureTimestampTicks >= previous.Value.CaptureTicks
        && current.CaptureTicks > previous.Value.CaptureTicks
      )
      {
        timeUs = InputTimelineMath.Interpolate(
          input.CaptureTimestampTicks,
          previous.Value.CaptureTicks,
          previous.Value.TimeUs,
          current.CaptureTicks,
          current.TimeUs
        );
      }
      else
      {
        timeUs = InputTimelineMath.BackProject(
          input.CaptureTimestampTicks,
          current.CaptureTicks,
          current.TimeUs,
          current.Rate
        );
      }

      AddInputLocked(timeUs, input.Key, ToRecordInputFlags(input), input.NativeCode, input.NativeFlags);
      mapped++;
    }

    if (mapped > 0)
      _pendingNativeInputs.RemoveRange(0, mapped);
  }

  private void FlushPendingNativeInputsLocked()
  {
    if (_completed)
      return;
    if (_pendingNativeInputs.Count == 0)
      return;
    if (!_previousInputAnchor.HasValue)
    {
      Data.InputUnmappedEvents += _pendingNativeInputs.Count;
      Data.InputDegradedReason = "no_valid_anchor";
      _pendingNativeInputs.Clear();
      return;
    }

    InputTimelineAnchor previous = _previousInputAnchor.Value;
    NativeInputTransition last = _pendingNativeInputs[_pendingNativeInputs.Count - 1];
    long deltaTicks = Math.Max(0L, last.CaptureTimestampTicks - previous.CaptureTicks);
    if (CaptureTicksToMicroseconds(deltaTicks) > 250_000L)
    {
      Data.InputDegradedEvents += _pendingNativeInputs.Count;
      Data.InputDegradedReason = "segment_tail_extrapolation_over_250ms";
    }
    InputTimelineAnchor extrapolated = new InputTimelineAnchor(
      last.CaptureTimestampTicks,
      previous.TimeUs + (long)(CaptureTicksToMicroseconds(deltaTicks) * previous.Rate),
      previous.Rate
    );
    MapPendingNativeInputsLocked(extrapolated, discontinuity: false);
  }

  private double EffectiveTimelineRateLocked()
  {
    if (GameplayEndTimeUsLocked().HasValue)
      return 1d;
    return Data.EffectivePitch.HasValue && Data.EffectivePitch.Value > 0f ? Data.EffectivePitch.Value : 1d;
  }

  private static long CaptureTicksToMicroseconds(long ticks)
  {
    return (long)(ticks * 1_000_000d / Stopwatch.Frequency);
  }

  private static double CaptureTicksToSeconds(long ticks)
  {
    return ticks / (double)Stopwatch.Frequency;
  }

  private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

  private void AddInputLocked(long timeUs, int key, RecordInputFlags flags, int nativeCode = -1, ulong nativeFlags = 0)
  {
    timeUs = _timeline.RecordInput(timeUs);
    Data.Inputs.Add(new RecordedInput(timeUs, key, flags, nativeCode, nativeFlags));
  }

  private readonly struct InputTimelineAnchor
  {
    public readonly long CaptureTicks;
    public readonly long TimeUs;
    public readonly double Rate;

    public InputTimelineAnchor(long captureTicks, long timeUs, double rate)
    {
      CaptureTicks = captureTicks;
      TimeUs = timeUs;
      Rate = rate;
    }
  }
}
