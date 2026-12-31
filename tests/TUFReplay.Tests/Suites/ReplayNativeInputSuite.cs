using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using TUFReplay;
using TUFReplay.Activity.Charts;
using TUFReplay.Activity.Migrations;
using TUFReplay.Activity.Models;
using TUFReplay.Activity.Queries;
using TUFReplay.Activity.Repositories;
using TUFReplay.Activity.Tracking;
using TUFReplay.Calibration.Analysis;
using TUFReplay.Calibration.Levels;
using TUFReplay.Calibration.Models;
using TUFReplay.Calibration.Playback;
using TUFReplay.Calibration.Sessions;
using TUFReplay.Microphone.Capture;
using TUFReplay.Microphone.Devices;
using TUFReplay.Microphone.Models;
using TUFReplay.Microphone.Playback;
using TUFReplay.Microphone.Processing;
using TUFReplay.Microphone.Recording;
using TUFReplay.Microphone.Repositories;
using TUFReplay.Microphone.Timing;
using TUFReplay.Recording.Input;
using TUFReplay.Recording.Models;
using TUFReplay.Recording.Sessions;
using TUFReplay.Replay.Levels;
using TUFReplay.Replay.Models;
using TUFReplay.Replay.NativeInput;
using TUFReplay.Replay.Patches;
using TUFReplay.Replay.Playback;
using TUFReplay.Replay.Preparation;
using TUFReplay.Replay.Sessions;
using TUFReplay.Replay.Timeline;
using TUFReplay.Replay.Transport;
using TUFReplay.Shared.Capture;
using TUFReplay.Shared.Database;
using TUFReplay.Shared.NativeInput;
using TUFReplay.Shared.Settings;
using TUFReplay.Shared.Unity;
using static TestFixture;

internal static class ReplayNativeInputSuite
{
  internal static void RunAll()
  {
    TestReplayInputStableOrder();
    TestReplayCsvParserCompatibility();
    TestCaptureIncompleteArtifactPolicy();
    TestNativeInputCsvRoundTrip();
    TestInputTimelineMath();
    TestFrozenGameplayStartAnchor();
    TestRecordingHitClockRegression();
    TestRecordingBufferedInputTiming();
    TestRecordingTimelineBoundariesAndReset();
    TestNativeInputRingBufferStress();
    TestReplayTimelineTimeMath();
    TestReplayClockOriginPolicy();
    TestReplayTimelineTopGlowPolicy();
    TestReplayTimelineJudgmentMapping();
    TestHitContextPlaybackPositionComparison();
    TestReplayNoFailPolicy();
    TestNativeInputUmmWindowInterlock();
    TestNativeInputPauseRequests();
    TestWindowsNativeModifierNormalization();
    TestWindowsPhysicalStateUsesCurrentDownBit();
    TestMacOsTimestampConversion();
    TestMicrophoneHostTimestampConversion();
    TestMacOsNativeShimAbi();
    TestMacOsReplayHardwareCoexistence();
    TestUnsupportedCaptureHasNoPollingFallback();
    TestReplayInputFormatGate();
    TestCrossPlatformNativeInputFallback();
    TestWindowsPhysicalKeyMetadata();
    TestReplayEditorTransitionRecoveryClassification();
    TestReplayRuntimeReadinessGate();
    TestReplaySchedulerChord();
    TestReplaySchedulerInfersInitialHeldFromFirstUp();
    TestNegativePreRollHeldStateRestore();
    TestReplayPumpTimingAndBatching();
    TestReplayPumpFocusAndReleaseAll();
    TestReplayPlayerBlockedFrames();
    TestReplayWorkerLosesForeground();
    TestReplayStopsWithoutHeartbeats();
    TestReplayPumpPauseSuspendsAndResumes();
    TestReplayPumpSeekReleasesEveryRecordedKey();
    TestMacOsSyntheticModifierFlags();
    TestReplayPumpClockJumpPreservesBacklog();
    TestReplayPumpCatchUpYieldBoundary();
    TestReplayPumpPartialEmissionRetry();
    ReplayNativeInputConcurrencySuite.RunAll();
    TestPreparedReplayDoesNotEmit();
    TestMiddleStartReplayInitializesFromPlayerControl();
  }

  private static void TestReplayInputStableOrder()
  {
    byte[] csv = System.Text.Encoding.UTF8.GetBytes("-100,9,3,30,0\n100,8,3,31,0\n100,9,2,30,0\n");
    List<RecordedInput> inputs = ReplayInputParser.Parse(csv, out long maxTimeUs);

    Assert(inputs.Count == 3, "Replay input parser dropped valid v2 events.");
    Assert(maxTimeUs == 100, "Replay input parser did not report the maximum timestamp.");
    Assert(inputs[0].TimeUs == -100 && inputs[1].Key == 8 && inputs[2].Key == 9, "Input order changed.");
    AssertThrowsInvalidData(
      () => ReplayInputParser.Parse(System.Text.Encoding.UTF8.GetBytes("100,9,3,30,0\n99,8,3,31,0\n")),
      "Replay input parser accepted a timestamp regression."
    );
  }

  private static void TestReplayCsvParserCompatibility()
  {
    byte[] inputCsv = System.Text.Encoding.UTF8.GetBytes("100,7,3,30,0\r\n200,8,2,31,1\n");
    List<RecordedInput> inputs = ReplayInputParser.Parse(inputCsv);

    Assert(inputs.Count == 2, "Replay input parser did not parse the v2 rows.");
    Assert(inputs[0].TimeUs == 100 && inputs[1].NativeCode == 31, "Replay input parser changed v2 fields.");
    AssertThrowsInvalidData(
      () => ReplayInputParser.Parse(System.Text.Encoding.UTF8.GetBytes("100,7,3\n")),
      "Three-column input was accepted."
    );
    AssertThrowsInvalidData(
      () => ReplayInputParser.Parse(System.Text.Encoding.UTF8.GetBytes("100,7,3,30,0\nmalformed\n")),
      "Partially malformed input payload was accepted."
    );

    byte[] hitCsv = System.Text.Encoding.UTF8.GetBytes("1,90.5,1.25,1,False,TRUE,-2.5,3E2,0,true,-4,4,12345\r\n");
    List<ReplayHitContext> contexts = ReplayHitContextParser.Parse(hitCsv);

    Assert(contexts.Count == 1, "Replay hit context parser did not parse the v2 row.");
    ReplayHitContext context = contexts[0];
    Assert(context.CurrentFloorID == 1 && context.CurrAngle == 90.5, "Replay hit context numbers changed.");
    Assert(context.OverloadCounter == 1.25f && context.TargetExitAngle == 300, "Replay float parsing changed.");
    Assert(context.NoFailHit && !context.IsAuto && context.NextFloorAuto, "Replay boolean parsing changed.");
    Assert(!context.MidspinInfiniteMargin && context.RDCAuto, "Replay boolean flag parsing changed.");
    Assert(context.CurFreeRoamSection == -4, "Replay signed integer parsing changed.");
    Assert(context.ResolvedHitMargin == 4 && context.TimeUs == 12_345L, "Stored judgment fields changed.");
    AssertThrowsInvalidData(
      () => ReplayHitContextParser.Parse(System.Text.Encoding.UTF8.GetBytes("2,0,0,0,0,0,1,2,0,0,0\n")),
      "Eleven-column hit context was accepted."
    );
    AssertThrowsInvalidData(
      () => ReplayHitContextParser.Parse(System.Text.Encoding.UTF8.GetBytes("2,0,0,0,0,0,1,2,0,0,0,4\n")),
      "Twelve-column hit context was accepted."
    );

    var payload = new RecordedRunPayload();
    payload.HitContexts.Add(
      new RecordedHitContext
      {
        CurrentFloorID = 3,
        CurrAngle = -0.25d,
        OverloadCounter = 0.75f,
        CachedAngle = 1.5d,
        TargetExitAngle = 2.5d,
        CurFreeRoamSection = 2,
        ResolvedHitMargin = 4,
        TimeUs = 1_234_567L,
      }
    );
    ReplayHitContext timedContext = ReplayHitContextParser.Parse(payload.ToHitContextCsvBytes())[0];
    Assert(timedContext.ResolvedHitMargin == 4, "13-column hit margin round-trip failed.");
    Assert(timedContext.TimeUs == 1_234_567L, "13-column judgment timestamp round-trip failed.");

    byte[] malformedTimedCsv = System.Text.Encoding.UTF8.GetBytes("2,0,0,0,0,0,1,2,0,0,0,4,not-a-time\n");
    AssertThrowsInvalidData(
      () => ReplayHitContextParser.Parse(malformedTimedCsv),
      "Malformed 13-column timestamp was accepted."
    );
  }

  private static void TestCaptureIncompleteArtifactPolicy()
  {
    var run = new RunRecord { Id = "capture" };
    var payload = new RecordedRunPayload();
    payload.HitContexts.Add(new RecordedHitContext { ResolvedHitMargin = 3 });

    RecordingPayloadBuilder.Apply(run, payload);
    Assert(run.ReplayArtifact == null, "Incomplete capture created a replay artifact.");
    Assert(
      run.ReplayUnavailableReason == ReplayUnavailableReasons.CaptureIncomplete,
      "Incomplete capture did not preserve its activity reason."
    );

    RecordedHitContext completeHit = payload.HitContexts[0];
    completeHit.TimeUs = 123L;
    payload.HitContexts[0] = completeHit;
    RecordingPayloadBuilder.Apply(run, payload);
    Assert(run.ReplayArtifact != null, "Complete v2 capture did not create a replay artifact.");
    Assert(run.ReplayUnavailableReason == null, "Completed capture retained a stale failure reason.");
  }

  private static void TestNativeInputCsvRoundTrip()
  {
    var payload = new RecordedRunPayload();
    payload.Inputs.Add(new RecordedInput(-125_000, 0xA2, RecordInputFlags.Async | RecordInputFlags.Down, 0x1D, 0x11));
    payload.Inputs.Add(new RecordedInput(250, 0xA2, RecordInputFlags.Async, 0x1D, 0x91));

    List<RecordedInput> parsed = ReplayInputParser.Parse(payload.ToInputCsvBytes());
    Assert(parsed.Count == 2, "Five-column input CSV did not round-trip.");
    Assert(
      parsed[0].TimeUs == -125_000 && parsed[0].NativeCode == 0x1D && parsed[0].NativeFlags == 0x11 && parsed[0].Down,
      "Five-column native metadata changed during round-trip."
    );
    Assert(parsed[1].NativeFlags == 0x91 && !parsed[1].Down, "Key-up native provenance was not preserved.");

    byte[] malformed = System.Text.Encoding.UTF8.GetBytes("1,65,3,30,not-a-flag\n2,66,3,31,1\n");
    AssertThrowsInvalidData(() => ReplayInputParser.Parse(malformed), "Malformed native metadata was accepted.");
  }

  private static void TestInputTimelineMath()
  {
    long frequency = System.Diagnostics.Stopwatch.Frequency;
    int[] frameRates = { 30, 60, 144, 240 };
    foreach (int frameRate in frameRates)
    {
      long frameTicks = frequency / frameRate;
      long eventTicks = frameTicks * 3 / 4;
      long mapped = InputTimelineMath.Interpolate(eventTicks, 0, 0, frameTicks, 1_000_000L / frameRate);
      long expected = 750_000L / frameRate;
      Assert(Math.Abs(mapped - expected) <= 2, "Frame-interior input interpolation changed at " + frameRate + " FPS.");
    }

    long stallTicks = frequency / 4;
    long stallMapped = InputTimelineMath.Interpolate(stallTicks / 2, 0, 1_000_000, stallTicks, 1_250_000);
    Assert(stallMapped == 1_125_000, "250 ms frame-stall interpolation attached input to a frame boundary.");

    long countdown = InputTimelineMath.BackProject(0, frequency / 2, 0, 1.0);
    Assert(Math.Abs(countdown + 500_000) <= 1, "First-anchor countdown back-projection lost negative time.");
    long pitched = InputTimelineMath.BackProject(0, frequency / 2, 0, 1.5);
    Assert(Math.Abs(pitched + 750_000) <= 1, "Pitch was not applied to first-anchor back-projection.");
  }

  private static void TestReplayClockOriginPolicy()
  {
    Assert(
      ReplayRunController.ShouldAlignPlayerControlOrigin(new ActiveReplayContext { StartTile = 0 }),
      "A level-beginning replay did not align PlayerControl to zero."
    );
    Assert(
      !ReplayRunController.ShouldAlignPlayerControlOrigin(
        new ActiveReplayContext
        {
          StartTile = 0,
          ReplayClockOffsetInitialized = true,
          ReplayClockOffsetUs = 859_607L,
        }
      ),
      "A first-tile replay aligned its clock again after the origin had already been established."
    );
    Assert(
      !ReplayRunController.ShouldAlignPlayerControlOrigin(new ActiveReplayContext { StartTile = 1 }),
      "A second-tile EnhancedCountdown replay incorrectly reset its progressed clock."
    );
    Assert(
      !ReplayRunController.ShouldAlignPlayerControlOrigin(new ActiveReplayContext { StartTile = 2 }),
      "An EnhancedCountdown middle start incorrectly reset its progressed clock."
    );

    var context = new ActiveReplayContext();
    ReplayClock.AlignRuntimeTime(context, rawTimeUs: 859_607L, targetTimeUs: 0L);
    Assert(ReplayClock.ApplyRuntimeOffset(context, 859_607L) == 0L, "First-tile runtime origin was not aligned.");
    Assert(ReplayClock.ApplyRuntimeOffset(context, 959_607L) == 100_000L, "Aligned replay clock did not advance.");

    TestFirstTileSeekClockLifecycle(initialRawOriginUs: -23_417L);
    TestFirstTileSeekClockLifecycle(initialRawOriginUs: 18_593L);
    TestMiddleStartSeekClockLifecycle(startTile: 1);
    TestMiddleStartSeekClockLifecycle(startTile: 490);
  }

  private static void TestFirstTileSeekClockLifecycle(long initialRawOriginUs)
  {
    var context = new ActiveReplayContext
    {
      StartTile = 0,
      Phase = ReplayPlaybackPhase.Running,
      RunStarted = true,
    };
    ReplayClock.AlignRuntimeTime(context, initialRawOriginUs, targetTimeUs: 0L);
    long originalOffsetUs = context.ReplayClockOffsetUs;
    Assert(context.ReplayClockOffsetInitialized, "First-tile startup did not initialize a runtime clock origin.");

    var scheduler = new ReplayInputScheduler(
      new List<RecordedInput>
      {
        Input(0L, 10, true),
        Input(100_000L, 10, false),
        Input(10_000_000L, 20, true),
        Input(10_100_000L, 20, false),
        Input(44_000_000L, 44, true),
        Input(44_100_000L, 44, false),
        Input(87_000_000L, 87, true),
        Input(87_100_000L, 87, false),
      }
    );

    long[] seekTargetsUs = { 44_000_000L, 87_000_000L, 87_000_000L, 10_000_000L, 10_000_000L, 0L };
    for (int i = 0; i < seekTargetsUs.Length; i++)
    {
      long targetTimeUs = seekTargetsUs[i];
      context.RunStarted = true;
      ReplayRunController.MarkRestartPrepared(context, preserveClockOrigin: true);

      Assert(
        context.ReplayClockOffsetInitialized && context.ReplayClockOffsetUs == originalOffsetUs,
        "Timeline seek restart discarded the established origin at target " + targetTimeUs + "."
      );
      Assert(
        !ReplayRunController.ShouldAlignPlayerControlOrigin(context),
        "Timeline seek at " + targetTimeUs + " became eligible for first-tile alignment again."
      );

      long rawTargetTimeUs = targetTimeUs + originalOffsetUs;
      long replayTimeUs = ReplayClock.ApplyRuntimeOffset(context, rawTargetTimeUs);
      Assert(
        replayTimeUs == targetTimeUs,
        "Raw checkpoint time did not map back to the requested logical seek target " + targetTimeUs + "."
      );
      Assert(
        ReplayClock.ApplyRuntimeOffset(context, rawTargetTimeUs + 137_000L) == targetTimeUs + 137_000L,
        "Replay clock did not advance from logical seek target " + targetTimeUs + "."
      );

      int expectedKey =
        targetTimeUs == 0L ? 10
        : targetTimeUs == 10_000_000L ? 20
        : (int)(targetTimeUs / 1_000_000L);
      var pausedSnapshot = new ReplayPlaybackSnapshot(
        replayTimeUs,
        timelineRate: 1d,
        gameplayRate: 1d,
        wonTimeUs: null,
        paused: true
      );
      var resumedSnapshot = new ReplayPlaybackSnapshot(
        replayTimeUs,
        timelineRate: 1d,
        gameplayRate: 1d,
        wonTimeUs: null,
        paused: false
      );

      List<int> pausedHeldKeys = scheduler.SeekToState(pausedSnapshot.TimelineTimeUs);
      RecordedInput? pausedNext = scheduler.PeekNext();
      List<int> resumedHeldKeys = scheduler.SeekToState(resumedSnapshot.TimelineTimeUs);
      RecordedInput? resumedNext = scheduler.PeekNext();
      Assert(
        pausedHeldKeys.Contains(expectedKey)
          && resumedHeldKeys.Contains(expectedKey)
          && pausedNext.HasValue
          && resumedNext.HasValue
          && pausedNext.Value.Key == expectedKey
          && resumedNext.Value.Key == expectedKey
          && pausedNext.Value.TimeUs == targetTimeUs + 100_000L
          && resumedNext.Value.TimeUs == pausedNext.Value.TimeUs,
        "Native input did not restore the same held state and next event at paused/resumed target " + targetTimeUs + "."
      );

      long pausedMicrophoneFrame = ReplayMicrophoneClock.ToFrame(
        pausedSnapshot,
        captureStartOffsetUs: 0L,
        sampleRate: 48_000,
        frameCount: 5_000_000L
      );
      long resumedMicrophoneFrame = ReplayMicrophoneClock.ToFrame(
        resumedSnapshot,
        captureStartOffsetUs: 0L,
        sampleRate: 48_000,
        frameCount: 5_000_000L
      );
      long expectedMicrophoneFrame = targetTimeUs * 48_000L / 1_000_000L;
      Assert(
        pausedSnapshot.TimelineTimeUs == targetTimeUs
          && resumedSnapshot.TimelineTimeUs == targetTimeUs
          && pausedMicrophoneFrame == expectedMicrophoneFrame
          && resumedMicrophoneFrame == expectedMicrophoneFrame,
        "Microphone frame did not use the shared replay target during a paused seek/resume at " + targetTimeUs + "."
      );
    }

    context.RunStarted = true;
    context.RealTimeClockStarted = true;
    context.RealTimeClockStartedAt = 1.25d;
    context.RealTimeClockStartTimeUs = 87_000_000L;
    ReplayRunController.MarkRestartPrepared(context);
    Assert(
      !context.ReplayClockOffsetInitialized && context.ReplayClockOffsetUs == 0L,
      "A full retry did not clear both runtime origin fields."
    );
    Assert(
      !context.RealTimeClockStarted && context.RealTimeClockStartedAt == 0d && context.RealTimeClockStartTimeUs == 0L,
      "A full retry retained the prior real-time clock state."
    );
    Assert(
      ReplayRunController.ShouldAlignPlayerControlOrigin(context),
      "A first-tile full retry did not become eligible for fresh origin alignment."
    );

    const long retriedRawOriginUs = 31_007L;
    ReplayClock.AlignRuntimeTime(context, retriedRawOriginUs, targetTimeUs: 0L);
    Assert(
      ReplayClock.ApplyRuntimeOffset(context, retriedRawOriginUs) == 0L
        && ReplayClock.ApplyRuntimeOffset(context, retriedRawOriginUs + 250_000L) == 250_000L,
      "A first-tile full retry did not establish and advance from its new zero origin."
    );
  }

  private static void TestMiddleStartSeekClockLifecycle(int startTile)
  {
    var context = new ActiveReplayContext { StartTile = startTile };
    long[] seekTargetsUs = { 44_000_000L, 87_000_000L, 10_000_000L, 0L };
    for (int i = 0; i < seekTargetsUs.Length; i++)
    {
      long targetTimeUs = seekTargetsUs[i];
      context.RunStarted = true;
      ReplayRunController.MarkRestartPrepared(context, preserveClockOrigin: true);
      Assert(
        !context.ReplayClockOffsetInitialized && context.ReplayClockOffsetUs == 0L,
        "Middle-start seek at tile " + startTile + " unexpectedly created a runtime origin offset."
      );
      Assert(
        !ReplayRunController.ShouldAlignPlayerControlOrigin(context),
        "Middle-start seek at tile " + startTile + " aligned its progressed clock to zero."
      );
      Assert(
        ReplayClock.ApplyRuntimeOffset(context, targetTimeUs) == targetTimeUs,
        "Middle-start seek at tile " + startTile + " changed the raw zero-offset mapping."
      );
    }

    context.RunStarted = true;
    ReplayRunController.MarkRestartPrepared(context);
    Assert(
      !context.ReplayClockOffsetInitialized && context.ReplayClockOffsetUs == 0L,
      "Middle-start full retry did not retain the default zero-offset mapping."
    );
    Assert(
      !ReplayRunController.ShouldAlignPlayerControlOrigin(context),
      "Middle-start full retry incorrectly became eligible for first-tile origin alignment."
    );
  }

  private static void TestFrozenGameplayStartAnchor()
  {
    long oneSecond = System.Diagnostics.Stopwatch.Frequency;
    double runningStart = RecordingSession.CalculateGameplayStartSongPosition(
      12d,
      oneSecond,
      0L,
      1d,
      timelineWasAdvancing: true
    );
    Assert(Math.Abs(runningStart - 11d) < 0.000001d, "A running gameplay start lost its pre-anchor time.");

    double frozenStart = RecordingSession.CalculateGameplayStartSongPosition(
      12d,
      oneSecond,
      0L,
      1d,
      timelineWasAdvancing: false
    );
    Assert(Math.Abs(frozenStart - 12d) < 0.000001d, "A frozen PlayerControl interval leaked into the replay timeline.");
  }

  private static void TestRecordingHitClockRegression()
  {
    var timeline = new RecordingTimeline();
    var payload = new RecordedRunPayload();
    long[] observed = { 112_144_159L, 112_143_770L, 112_143_900L, 112_150_000L };
    long[] expected = { 112_144_159L, 112_144_159L, 112_144_159L, 112_150_000L };
    // Reproduce the observed 389 us regression without any intervening input.
    for (int i = 0; i < observed.Length; i++)
    {
      payload.HitContexts.Add(
        new RecordedHitContext
        {
          CurrentFloorID = 940 + i,
          ResolvedHitMargin = 4,
          TimeUs = timeline.RecordHit(observed[i]),
        }
      );
    }
    List<ReplayHitContext> parsed = ReplayHitContextParser.Parse(payload.ToHitContextCsvBytes());
    Assert(parsed.Count == expected.Length, "Clock correction dropped or reordered hit contexts.");
    for (int i = 0; i < expected.Length; i++)
    {
      Assert(parsed[i].TimeUs == expected[i], "Hit clock regression was not clamped until the clock caught up.");
      Assert(parsed[i].CurrentFloorID == 940 + i && parsed[i].ResolvedHitMargin == 4, "Hit metadata changed.");
    }
  }

  private static void TestRecordingBufferedInputTiming()
  {
    var timeline = new RecordingTimeline();
    Assert(timeline.RecordInput(-10_000L) == -10_000L, "Negative pre-roll input was lost.");
    Assert(timeline.RecordHit(20_000L) == 20_000L, "The first hit changed time.");
    Assert(timeline.RecordInput(15_000L) == 15_000L, "A hit pushed an earlier buffered native input forward.");
    Assert(timeline.RecordInput(14_000L) == 15_000L, "Buffered input ordering regressed.");
    Assert(timeline.Clamp(16_000L) == 20_000L, "Delayed native input lowered the shared timeline floor.");
    Assert(timeline.RecordHit(19_000L) == 20_000L, "A hit regressed after delayed native input.");
    Assert(timeline.RecordInput(25_000L) == 25_000L, "Forward native input timing changed.");
    Assert(timeline.RecordHit(24_000L) == 25_000L, "A hit preceded an already recorded later input.");
  }

  private static void TestRecordingTimelineBoundariesAndReset()
  {
    var timeline = new RecordingTimeline();
    Assert(timeline.Clamp(-10_000L) == -10_000L, "An empty timeline lost its negative time.");
    Assert(timeline.RecordHit(-1L) == 0L, "A hit kept a negative timestamp.");
    timeline.RecordHit(30_000L);
    Assert(timeline.RecordBoundary(29_000L) == 30_000L, "Clear/terminal time preceded the latest hit.");
    Assert(timeline.RecordInput(28_000L) == 30_000L, "An input crossed a committed clear/terminal boundary.");
    Assert(timeline.RecordInput(40_000L) == 40_000L, "Post-clear input stopped advancing.");
    Assert(timeline.RecordBoundary(39_000L) == 40_000L, "Terminal time preceded the latest input.");
    Assert(
      timeline.RecordTerminal(30_000L, 9_000_000L) == 40_000L,
      "Final input draining left the committed terminal behind recorded events."
    );
    Assert(
      timeline.RecordTerminal(40_000L, 9_000_000L) == 40_000L,
      "Finalization added idle death-screen time to an already committed terminal."
    );
    timeline.Reset();
    Assert(timeline.RecordInput(-5_000L) == -5_000L, "A retry retained the prior input floor.");
    Assert(timeline.RecordHit(1_000L) == 1_000L, "A retry retained the prior hit floor.");
    Assert(
      timeline.RecordTerminal(null, -1_000L) == 1_000L,
      "A fresh terminal preceded its accepted hits after a clock reset."
    );
  }

  private static void TestNativeInputRingBufferStress()
  {
    var buffer = new NativeInputTransitionRingBuffer();
    var drain = new NativeInputTransition[256];
    int expected = 0;
    int drainedTotal = 0;
    for (int chord = 0; chord < 1_000; chord++)
    {
      for (int key = 0; key < 32; key++)
      {
        int sequence = chord * 32 + key;
        Assert(
          buffer.TryEnqueue(new NativeInputTransition(sequence, sequence, key + 1, true, false, key + 1, 0)),
          "Ring buffer overflowed during regularly drained 32-key chord stress."
        );
      }

      if ((chord & 3) != 3)
        continue;
      int count = buffer.DrainTo(drain);
      for (int i = 0; i < count; i++)
        Assert(drain[i].CaptureTimestampTicks == expected++, "Ring buffer changed native callback ordering.");
      drainedTotal += count;
    }

    int remaining;
    while ((remaining = buffer.DrainTo(drain)) > 0)
    {
      for (int i = 0; i < remaining; i++)
        Assert(drain[i].CaptureTimestampTicks == expected++, "Ring buffer changed tail ordering.");
      drainedTotal += remaining;
    }
    Assert(drainedTotal == 32_000, "Ring buffer stress test lost transitions.");
    Assert(
      WindowsLowLevelKeyboardEventSource.NormalizeModifierKey(0x10, 0x36, false) == 0xA1,
      "Right Shift was not normalized."
    );
    Assert(
      WindowsLowLevelKeyboardEventSource.NormalizeModifierKey(0x11, 0x1D, true) == 0xA3,
      "Right Ctrl was not normalized."
    );
    Assert(
      WindowsLowLevelKeyboardEventSource.NormalizeModifierKey(0x12, 0x38, true) == 0xA5,
      "Right Alt was not normalized."
    );
  }

  private static void TestReplayTimelineTimeMath()
  {
    var cleared = new ActiveReplayContext
    {
      Result = "cleared",
      TerminalTimeUs = 12_000_000L,
      Meta = new ReplayMetadata { wonTimeUs = 8_000_000L },
    };
    var failed = new ActiveReplayContext
    {
      Result = "failed",
      TerminalTimeUs = 12_000_000L,
      Meta = new ReplayMetadata { wonTimeUs = 8_000_000L },
    };

    Assert(
      ReplaySessionService.TimelineDurationTimeUs(cleared) == 12_000_000L,
      "Cleared timeline did not go on through the clear screen to terminalTimeUs."
    );
    Assert(ReplaySessionService.TimelineRunEndTimeUs(cleared) == 8_000_000L, "Cleared run did not end at wonTimeUs.");
    Assert(
      ReplaySessionService.TimelineDurationTimeUs(failed) == 12_000_000L,
      "Failed timeline did not use terminalTimeUs."
    );
    Assert(
      ReplayPlaybackCoordinator.ResolveReplayEndTimeUs(
        new ReplayMetadata { failedTimeUs = 9_000_000L, terminalTimeUs = 12_000_000L },
        "failed",
        11_000_000L
      ) == 9_000_000L,
      "A failed replay did not end at the death before its fail screen."
    );
    Assert(
      ReplayPlaybackCoordinator.ResolveReplayEndTimeUs(
        new ReplayMetadata { terminalTimeUs = 9_000_000L },
        "failed",
        9_500_000L
      ) == 9_500_000L,
      "An older failed replay did not end at its recorded end."
    );
    Assert(
      ReplayPlaybackCoordinator.ResolveReplayEndTimeUs(
        new ReplayMetadata { wonTimeUs = 8_000_000L, terminalTimeUs = 12_000_000L },
        "cleared",
        11_000_000L
      ) == 12_000_000L,
      "A cleared replay did not keep its recorded end."
    );
    Assert(
      ReplayPlaybackCoordinator.ResolveFailScreenEndTimeUs(
        new ReplayMetadata { failedTimeUs = 9_000_000L, terminalTimeUs = 12_000_000L },
        "failed"
      ) == 12_000_000L,
      "A failed replay did not play its fail screen until the recorded retry or editor return."
    );
    Assert(
      ReplayPlaybackCoordinator.ResolveFailScreenEndTimeUs(new ReplayMetadata { terminalTimeUs = 9_000_000L }, "failed")
        == null,
      "An older failed replay without a fail time played a fail screen."
    );
    Assert(
      ReplayPlaybackCoordinator.ResolveFailScreenEndTimeUs(
        new ReplayMetadata { wonTimeUs = 8_000_000L, terminalTimeUs = 12_000_000L },
        "cleared"
      ) == null,
      "A cleared replay played a fail screen."
    );
    Assert(
      ReplaySessionService.ClampTimelineSeekTime(-1L, 8_000_000L) == 0L,
      "Timeline seek did not clamp to the beginning."
    );
    Assert(
      ReplaySessionService.ClampTimelineSeekTime(8_000_000L, 8_000_000L) == 7_999_999L,
      "Timeline seek did not stay before the terminal boundary."
    );
    Assert(
      Math.Abs(ReplaySessionService.ToNormalizedTimelineTime(4_000_000L, 8_000_000L) - 0.5f) < 0.0001f,
      "Timeline normalized time calculation changed."
    );
  }

  private static void TestReplayTimelineTopGlowPolicy()
  {
    Assert(
      ReplaySessionService.ShouldTimelineTopGlowBeActive(hasLit: true, tileFlashStyle: 0),
      "A passed floor lost its normal timeline top glow."
    );
    Assert(
      !ReplaySessionService.ShouldTimelineTopGlowBeActive(hasLit: false, tileFlashStyle: 0),
      "A future floor retained its normal timeline top glow."
    );
    Assert(
      ReplaySessionService.ShouldTimelineTopGlowBeActive(hasLit: false, tileFlashStyle: 4),
      "AlwaysOn did not preserve the future floor top glow."
    );
    Assert(
      !ReplaySessionService.ShouldTimelineTopGlowBeActive(hasLit: true, tileFlashStyle: 5),
      "AlwaysBlack enabled a passed floor top glow."
    );
  }

  private static void TestReplayTimelineJudgmentMapping()
  {
    var expected = new (int Margin, ReplayTimelineJudgmentKind Kind)[]
    {
      (11, ReplayTimelineJudgmentKind.Overload),
      (0, ReplayTimelineJudgmentKind.TooEarly),
      (1, ReplayTimelineJudgmentKind.Early),
      (2, ReplayTimelineJudgmentKind.EarlyPerfect),
      (3, ReplayTimelineJudgmentKind.Perfect),
      (4, ReplayTimelineJudgmentKind.Perfect),
      (5, ReplayTimelineJudgmentKind.Perfect),
      (12, ReplayTimelineJudgmentKind.Perfect),
      (6, ReplayTimelineJudgmentKind.LatePerfect),
      (7, ReplayTimelineJudgmentKind.Late),
      (8, ReplayTimelineJudgmentKind.TooLate),
      (10, ReplayTimelineJudgmentKind.Miss),
    };

    foreach ((int margin, ReplayTimelineJudgmentKind expectedKind) in expected)
    {
      Assert(
        ReplayTimelineJudgmentMath.TryMapHitMarginValue(
          margin,
          RunJudgmentSystem.ModernClassic,
          out ReplayTimelineJudgmentKind actualKind
        )
          && actualKind == expectedKind,
        "Replay timeline judgment mapping changed for " + margin + "."
      );
    }

    Assert(
      !ReplayTimelineJudgmentMath.TryMapHitMarginValue(9, RunJudgmentSystem.ModernClassic, out _),
      "Multipress was included in timeline judgments."
    );
    Assert(
      !ReplayTimelineJudgmentMath.TryMapHitMarginValue(13, RunJudgmentSystem.ModernClassic, out _),
      "OverPress was included in timeline judgments."
    );

    Assert(
      ReplayTimelineJudgmentMath.TryMapHitMarginValue(
        3,
        RunJudgmentSystem.ModernCompetitive,
        out ReplayTimelineJudgmentKind perfectMinus
      )
        && perfectMinus == ReplayTimelineJudgmentKind.PerfectMinus,
      "Competitive PerfectMinus was not preserved."
    );
    Assert(
      ReplayTimelineJudgmentMath.TryMapHitMarginValue(
        4,
        RunJudgmentSystem.ModernCompetitive,
        out ReplayTimelineJudgmentKind xPerfect
      )
        && xPerfect == ReplayTimelineJudgmentKind.XPerfect,
      "Competitive XPerfect was not preserved."
    );
    Assert(
      ReplayTimelineJudgmentMath.TryMapHitMarginValue(
        5,
        RunJudgmentSystem.ModernCompetitive,
        out ReplayTimelineJudgmentKind perfectPlus
      )
        && perfectPlus == ReplayTimelineJudgmentKind.PerfectPlus,
      "Competitive PerfectPlus was not preserved."
    );
  }

  private static void TestHitContextPlaybackPositionComparison()
  {
    Assert(
      ReplayHitContextPlayer.ComparePlaybackPosition(2627, 0, 2628, 0) < 0,
      "A future hit-context floor was not treated as pending."
    );
    Assert(
      ReplayHitContextPlayer.ComparePlaybackPosition(2628, 0, 2628, 0) == 0,
      "The current hit-context position did not compare equal."
    );
    Assert(
      ReplayHitContextPlayer.ComparePlaybackPosition(2629, 0, 2628, 0) > 0,
      "A skipped hit-context floor was not treated as an error."
    );
    Assert(
      ReplayHitContextPlayer.ComparePlaybackPosition(2628, 1, 2628, 0) > 0,
      "A skipped free-roam section was not treated as an error."
    );
  }

  private static void TestReplayNoFailPolicy()
  {
    Assert(!ReplayFailPolicy.ShouldUseReplayNoFail(null), "Missing replay context enabled No-Fail.");
    Assert(!ReplayFailPolicy.ShouldUseReplayNoFail(new ActiveReplayContext()), "A normal replay enabled No-Fail.");
    Assert(
      ReplayFailPolicy.ShouldUseReplayNoFail(new ActiveReplayContext { NoFailMode = true }),
      "A No-Fail replay did not enable No-Fail."
    );
  }

  private static void TestNativeInputUmmWindowInterlock()
  {
    NativeInputUmmWindowInterlock.Reset();
    NativeInputUmmWindowInterlock.SetWindowOpenAt(true, 1_000L);
    Assert(NativeInputUmmWindowInterlock.IsBlockedAt(1_000L), "UMM open did not block native input.");

    NativeInputUmmWindowInterlock.SetWindowOpenAt(false, 2_000L);
    Assert(
      NativeInputUmmWindowInterlock.IsBlockedAt(2_000L),
      "UMM close did not preserve the native-input stabilization window."
    );
    Assert(
      !NativeInputUmmWindowInterlock.IsBlockedAt(long.MaxValue),
      "Native input remained blocked after the stabilization window."
    );

    NativeInputUmmWindowInterlock.Reset();
    Assert(NativeInputUmmWindowInterlock.ShouldPollManagerWindowAt(10_000L), "UMM fallback did not poll immediately.");
    Assert(
      !NativeInputUmmWindowInterlock.ShouldPollManagerWindowAt(10_000L),
      "UMM fallback polled twice in the same interval."
    );
    Assert(
      !NativeInputUmmWindowInterlock.ShouldPollManagerWindowAt(
        10_000L + NativeInputUmmWindowInterlock.FallbackPollIntervalTicks - 1
      ),
      "UMM fallback ignored its polling interval."
    );
    Assert(
      NativeInputUmmWindowInterlock.ShouldPollManagerWindowAt(
        10_000L + NativeInputUmmWindowInterlock.FallbackPollIntervalTicks
      ),
      "UMM fallback did not resume after its polling interval."
    );
    NativeInputUmmWindowInterlock.ConfigureManagerWindowPatch(available: true, synchronize: false);
    Assert(
      !NativeInputUmmWindowInterlock.ShouldPollManagerWindowAt(long.MaxValue),
      "UMM reflection fallback remained active after the Harmony patch was available."
    );
    NativeInputUmmWindowInterlock.Reset();
  }

  private static void TestNativeInputPauseRequests()
  {
    NativeInputUmmWindowInterlock.Reset();
    NativeInputPauseRequests.Reset();
    Assert(!NativeInputPauseRequests.IsBlockedAt(1_000L), "Native input started paused without a request.");

    Assert(NativeInputPauseRequests.RequestAt("A.Settings", 1_000L), "The first request did not start the pause.");
    Assert(!NativeInputPauseRequests.RequestAt("A.Settings", 1_100L), "A repeated request started a second pause.");
    Assert(!NativeInputPauseRequests.RequestAt("B.Editor", 1_200L), "A second owner restarted the held pause.");
    Assert(NativeInputPauseRequests.IsBlockedAt(1_200L), "A held request did not pause native input.");
    Assert(
      NativeInputPauseGate.TryGetBlockReason(out string reason) && reason == "mod_pause_requested_or_stabilizing",
      "The pause gate did not report the mod request."
    );

    Assert(!NativeInputPauseRequests.ReleaseAt("A.Settings", 2_000L), "Releasing one of two owners ended the pause.");
    Assert(NativeInputPauseRequests.IsHeld, "The remaining owner's request was dropped.");
    Assert(!NativeInputPauseRequests.ReleaseAt("Unknown", 2_000L), "Releasing an unknown owner ended the pause.");

    Assert(NativeInputPauseRequests.ReleaseAt("B.Editor", 3_000L), "The last release did not end the pause.");
    Assert(!NativeInputPauseRequests.IsHeld, "The pause stayed held after every owner released.");
    Assert(NativeInputPauseRequests.IsBlockedAt(3_000L), "The last release skipped the stabilization window.");
    Assert(
      !NativeInputPauseRequests.IsBlockedAt(3_000L + NativeInputPauseGate.ResumeDelayTicks),
      "Native input stayed paused after the stabilization window."
    );
    Assert(!NativeInputPauseRequests.ReleaseAt("B.Editor", 4_000L), "A repeated release ended the pause twice.");

    NativeInputPauseRequests.RequestAt("A.Settings", 5_000L);
    NativeInputUmmWindowInterlock.SetWindowOpenAt(true, 5_000L);
    Assert(
      NativeInputPauseGate.TryGetBlockReason(out reason) && reason == "umm_window_open_or_stabilizing",
      "The pause gate did not report the UMM window first."
    );
    NativeInputPauseRequests.ReleaseAt("A.Settings", 5_100L);
    Assert(NativeInputPauseGate.IsHeld, "Releasing a mod request ignored the open UMM window.");

    AssertThrows<ArgumentException>(() => NativeInputPause.Request(null), "A null owner was accepted.");
    AssertThrows<ArgumentException>(() => NativeInputPause.Release(" "), "A blank owner was accepted.");

    NativeInputUmmWindowInterlock.Reset();
    NativeInputPauseRequests.Reset();
  }

  private static void TestReplaySchedulerChord()
  {
    var inputs = new List<RecordedInput>();
    for (int key = 1; key <= 128; key++)
      inputs.Add(Input(100, key, true));

    var scheduler = new ReplayInputScheduler(inputs);
    var chord = new List<RecordedInput>();
    Assert(scheduler.CopyNextTimestampGroup(chord) == 128, "128-key chord was truncated.");
    for (int i = 0; i < chord.Count; i++)
      Assert(chord[i].Key == i + 1, "Chord order changed.");
  }

  private static void TestReplaySchedulerInfersInitialHeldFromFirstUp()
  {
    int[] initiallyHeld = { 44, 43, 11, 41 };
    var inputs = new List<RecordedInput>();
    for (int i = 0; i < initiallyHeld.Length; i++)
      inputs.Add(Input(100, initiallyHeld[i], false));
    inputs.Add(Input(100, 12, true));
    for (int i = 0; i < initiallyHeld.Length; i++)
      inputs.Add(Input(200, initiallyHeld[i], true));

    var scheduler = new ReplayInputScheduler(inputs);
    Assert(scheduler.InitialHeldCount == 4, "First-up CSV transitions did not infer the initial held state.");

    List<NativeInputKey> beforeFirstTransition = scheduler.SeekToNativeState(0);
    Assert(beforeFirstTransition.Count == 4, "Replay start normalized or omitted inferred held keys.");
    for (int i = 0; i < initiallyHeld.Length; i++)
      Assert(
        beforeFirstTransition.Exists(key => key.Key == initiallyHeld[i]),
        "Replay start omitted an inferred held key. key=" + initiallyHeld[i]
      );
    Assert(
      !beforeFirstTransition.Exists(key => key.Key == 12),
      "A key whose first transition was down was incorrectly inferred as initially held."
    );

    Assert(scheduler.SeekToNativeState(100).Count == 1, "First key-up transitions did not clear inferred state.");
    List<NativeInputKey> afterRepress = scheduler.SeekToNativeState(200);
    Assert(afterRepress.Count == 5, "Release/re-press transitions did not rebuild the CSV state.");

    var emitter = new CapturingEmitter();
    var pumpScheduler = new ReplayInputScheduler(inputs);
    using var pump = new ReplayNativeInputPump(pumpScheduler, emitter);
    pump.ResetTo(0, 1d, true);
    Assert(emitter.WaitForBatchCount(1), "Inferred initial held keys were not emitted at replay start.");
    Assert(emitter.Snapshot()[0].Length == 4, "Replay normalized unrelated CSV keys at startup.");
  }

  private static void TestWindowsPhysicalKeyMetadata()
  {
    RecordInputFlags mainEnterFlags = RecordInputFlags.Async | RecordInputFlags.Down;
    RecordInputFlags keypadEnterFlags = mainEnterFlags | RecordInputFlags.ExtendedKey;
    var inputs = new List<RecordedInput>
    {
      new RecordedInput(0, 0x0D, mainEnterFlags),
      new RecordedInput(0, 0x0D, keypadEnterFlags),
    };

    var scheduler = new ReplayInputScheduler(inputs);
    List<NativeInputKey> held = scheduler.SeekToNativeState(0);
    Assert(held.Count == 2, "Main Enter and numpad Enter collapsed into one held key.");
    Assert(held.Exists(key => key.Key == 0x0D && !key.ExtendedKey), "Main Enter identity was lost.");
    Assert(held.Exists(key => key.Key == 0x0D && key.ExtendedKey), "Numpad Enter identity was lost.");

    var payload = new RecordedRunPayload();
    payload.Inputs.AddRange(inputs);
    List<RecordedInput> roundTrip = ReplayInputParser.Parse(payload.ToInputCsvBytes());
    Assert(roundTrip.Count == 2 && roundTrip[1].ExtendedKey, "Extended-key flag was not preserved in CSV.");

    Assert(WindowsNativeInputKey.IsExtended(0x2C), "Print Screen must be treated as extended.");
    Assert(WindowsNativeInputKey.IsExtended(0x5D), "Menu/Application must be treated as extended.");
    Assert(!WindowsNativeInputKey.IsExtended(0x90), "Num Lock must not use the E0 extended-key flag.");
    Assert(!WindowsNativeInputKey.IsExtended(0xA0), "Left Shift must not be treated as extended.");

    var emitter = new WindowsNativeInputEmitter();
    Assert(emitter.IsSupported(0x1B), "Escape must be replayable.");
    Assert(!emitter.IsSupported(0x10), "Generic Shift must remain filtered to avoid duplicate modifier events.");
  }

  private static void TestCrossPlatformNativeInputFallback()
  {
    bool currentIsMac = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
      System.Runtime.InteropServices.OSPlatform.OSX
    );
    bool currentIsWindows = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(
      System.Runtime.InteropServices.OSPlatform.Windows
    );
    if (!currentIsMac && !currentIsWindows)
      return;

    string sourcePlatform = currentIsMac ? "windows" : "macos";
    int sourceA = currentIsMac ? 0x41 : 0x00;
    var meta = new ReplayMetadata
    {
      metadataVersion = 1,
      inputKeySpace = NativeInputKeyCodeMapper.NativeKeySpace,
      inputNativePlatform = sourcePlatform,
      inputFormat = RecordedRunPayload.NativeInputFormatV2,
    };
    var foreignInputs = new List<RecordedInput>
    {
      new RecordedInput(1, sourceA, RecordInputFlags.Async | RecordInputFlags.Down, 0x1E, 0x91),
    };
    List<RecordedInput> normalized = NativeInputKeyCodeMapper.NormalizeForPlayback(
      foreignInputs,
      meta,
      out int dropped
    );
    Assert(dropped == 0 && normalized.Count == 1, "Cross-platform logical key fallback dropped a supported key.");
    Assert(
      NativeInputKeyCodeMapper.TryConvertLogicalKey(LogicalKeyboardKey.A, out int expectedA)
        && normalized[0].Key == expectedA,
      "Cross-platform logical key fallback produced the wrong current-platform key."
    );
    Assert(!normalized[0].HasNativeMetadata, "Foreign-platform scan code or flags leaked into native emission.");

    if (!currentIsMac)
      return;
    // Korean layouts record Right Alt as VK_HANGUL; another platform must still press Right Alt.
    var korean = NativeInputKeyCodeMapper.NormalizeForPlayback(
      new List<RecordedInput>
      {
        new RecordedInput(
          1,
          0x15,
          RecordInputFlags.Async | RecordInputFlags.Down | RecordInputFlags.ExtendedKey,
          0x38,
          0x01
        ),
      },
      meta,
      out int koreanDropped
    );
    Assert(
      koreanDropped == 0
        && NativeInputKeyCodeMapper.TryConvertLogicalKey(LogicalKeyboardKey.RAlt, out int rightAlt)
        && korean[0].Key == rightAlt,
      "A Korean-layout Right Alt was dropped or mapped to another key on macOS."
    );
  }

  private static void TestWindowsNativeModifierNormalization()
  {
    Assert(WindowsLowLevelKeyboardEventSource.NormalizeModifierKey(0x10, 0x2A, false) == 0xA0, "Left Shift changed.");
    Assert(WindowsLowLevelKeyboardEventSource.NormalizeModifierKey(0x10, 0x36, false) == 0xA1, "Right Shift changed.");
    Assert(WindowsLowLevelKeyboardEventSource.NormalizeModifierKey(0x11, 0x1D, false) == 0xA2, "Left Ctrl changed.");
    Assert(WindowsLowLevelKeyboardEventSource.NormalizeModifierKey(0x11, 0x1D, true) == 0xA3, "Right Ctrl changed.");
    Assert(WindowsLowLevelKeyboardEventSource.NormalizeModifierKey(0x12, 0x38, false) == 0xA4, "Left Alt changed.");
    Assert(WindowsLowLevelKeyboardEventSource.NormalizeModifierKey(0x12, 0x38, true) == 0xA5, "Right Alt changed.");
    Assert(WindowsLowLevelKeyboardEventSource.NormalizeModifierKey(0x45, 0x12, false) == 0x45, "Ordinary VK changed.");
    Assert(
      !WindowsNativeInputKey.NormalizeExtended(0xA1, 0x36, true),
      "Right Shift hook provenance leaked into KEYEVENTF_EXTENDEDKEY."
    );
    Assert(
      !WindowsNativeInputKey.NormalizeExtended(0xA1, 0x36, false),
      "Right Shift was treated as an E0 extended key."
    );
    Assert(WindowsNativeInputKey.NormalizeExtended(0xA3, 0x1D, true), "Right Ctrl lost its E0 extended-key flag.");
    Assert(WindowsNativeInputKey.NormalizeExtended(0xA5, 0x38, true), "Right Alt lost its E0 extended-key flag.");
  }

  private static void TestWindowsPhysicalStateUsesCurrentDownBit()
  {
    Assert(
      WindowsLowLevelKeyboardEventSource.IsAsyncKeyDown(unchecked((short)0x8000)),
      "Windows physical state ignored the current-down bit."
    );
    Assert(
      !WindowsLowLevelKeyboardEventSource.IsAsyncKeyDown(0x0001),
      "Windows physical state treated the recent-press bit as currently down."
    );
    Assert(
      !WindowsLowLevelKeyboardEventSource.IsAsyncKeyDown(0),
      "Windows physical state reported an idle key as down."
    );
  }

  private static void TestReplayInputFormatGate()
  {
    var current = new StoredReplayRun
    {
      EngineId = ReplayFormat.EngineId,
      FormatVersion = ReplayFormat.FormatVersion,
      InputCsv = Array.Empty<byte>(),
      HitContextCsv = Array.Empty<byte>(),
      MetaJson = "{}",
    };
    Assert(
      ReplayPlaybackCoordinator.ValidateReplayArtifact(current, out _, out _),
      "Current replay artifact was rejected."
    );

    current.ReplayUnavailableReason = ReplayUnavailableReasons.LegacyEngine;
    Assert(
      !ReplayPlaybackCoordinator.ValidateReplayArtifact(current, out string legacyCode, out _)
        && legacyCode == ReplayUnavailableReasons.LegacyEngine,
      "Imported legacy run was accepted."
    );
    current.ReplayUnavailableReason = null;
    current.EngineId = "other.engine";
    Assert(
      !ReplayPlaybackCoordinator.ValidateReplayArtifact(current, out string engineCode, out _)
        && engineCode == ReplayUnavailableReasons.UnsupportedEngine,
      "Unsupported engine was accepted."
    );
    current.EngineId = ReplayFormat.EngineId;
    current.FormatVersion = ReplayFormat.FormatVersion + 1;
    Assert(
      !ReplayPlaybackCoordinator.ValidateReplayArtifact(current, out string formatCode, out _)
        && formatCode == ReplayUnavailableReasons.UnsupportedFormat,
      "Unsupported replay format was accepted."
    );
    current.FormatVersion = ReplayFormat.FormatVersion;
    current.InputCsv = null;
    Assert(
      !ReplayPlaybackCoordinator.ValidateReplayArtifact(current, out string missingCode, out _)
        && missingCode == ReplayUnavailableReasons.PayloadMissing,
      "Missing replay payload was accepted."
    );
  }

  private static void AssertThrowsInvalidData(Action action, string message)
  {
    try
    {
      action();
    }
    catch (System.IO.InvalidDataException)
    {
      return;
    }
    throw new InvalidOperationException(message);
  }

  private static void TestUnsupportedCaptureHasNoPollingFallback()
  {
    if (
      System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)
      || System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX)
    )
      return;

    INativeInputEventSource source = NativeInputEventSourceFactory.CreatePrimary();
    Assert(source.Name == "unsupported-native-input", "A non-Windows capture fallback was enabled.");
    Assert(source.SnapshotKeyCodes.Count == 0, "Unsupported capture exposed polling keys.");
    bool rejected = false;
    try
    {
      source.Start(_ => { });
    }
    catch (PlatformNotSupportedException)
    {
      rejected = true;
    }
    Assert(rejected && !source.IsRunning, "Unsupported capture did not fail explicitly.");
  }

  private static void TestMacOsTimestampConversion()
  {
    long origin = 123_456;
    long second = System.Diagnostics.Stopwatch.Frequency;
    var converter = new CaptureHostClock(1_000_000, origin);
    Assert(
      Math.Abs(converter.ToStopwatchTicks(1_001_000_000) - (origin + second)) <= 1,
      "Host nanoseconds did not map to Stopwatch ticks."
    );
    Assert(
      converter.ToHostNanoseconds(origin + second) == 1_001_000_000,
      "Stopwatch ticks did not map to host nanoseconds."
    );
  }

  private static void TestMicrophoneHostTimestampConversion()
  {
    long frequency = System.Diagnostics.Stopwatch.Frequency;
    const ulong hostOrigin = 9_007_199_254_740_993UL;
    const ulong second = 1_000_000_000UL;
    var before = new CaptureHostClock(hostOrigin, frequency * 20);
    var after = new CaptureHostClock(hostOrigin + second * 10, frequency * 30);
    ulong firstSample = hostOrigin + second;
    Assert(before.ToHostNanoseconds(frequency * 21) == firstSample, "Camera boundary lost host timestamp precision.");
    Assert(
      after.ToHostNanoseconds(frequency * 21) == firstSample,
      "Camera boundary shifted with delayed IPC delivery."
    );
    Assert(Math.Abs(before.ToStopwatchTicks(firstSample) - frequency * 21) <= 1, "First sample clock mapping changed.");
    Assert(
      Math.Abs(before.ToStopwatchTicks(firstSample) - after.ToStopwatchTicks(firstSample)) <= 1,
      "Helper response latency shifted the first sample timestamp."
    );
    if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX))
    {
      // The helper may run natively while ADOFAI runs under Rosetta, so host
      // times must be nanoseconds, never this process's mach_absolute_time units.
      CaptureHostClock clock = CaptureHostClock.CaptureSystemClock();
      ulong hostNow = clock.ToHostNanoseconds(System.Diagnostics.Stopwatch.GetTimestamp());
      ulong machNow = MacOsMachClock.Nanoseconds();
      ulong difference = hostNow > machNow ? hostNow - machNow : machNow - hostNow;
      Assert(difference < 50_000_000UL, "macOS host time is not in mach nanoseconds. difference=" + difference);
    }
  }

  private static class MacOsMachClock
  {
    public static ulong Nanoseconds()
    {
      Assert(
        MachTimebaseInfo(out MachTimebase timebase) == 0 && timebase.Denominator != 0,
        "mach_timebase_info failed."
      );
      return (ulong)((System.Numerics.BigInteger)MachAbsoluteTime() * timebase.Numerator / timebase.Denominator);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MachTimebase
    {
      public uint Numerator;
      public uint Denominator;
    }

    [System.Runtime.InteropServices.DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "mach_absolute_time")]
    private static extern ulong MachAbsoluteTime();

    [System.Runtime.InteropServices.DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "mach_timebase_info")]
    private static extern int MachTimebaseInfo(out MachTimebase info);
  }

  private static void TestMacOsNativeShimAbi()
  {
    if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX))
      return;
    Assert(
      MacOsCGEventNativeLibrary.TryLoad(out MacOsCGEventNativeLibrary library, out string failure),
      "macOS native input shim did not load: " + failure
    );
    MacOsInputAccess access = library.CheckAccess();
    Assert(
      access == MacOsInputAccess.Granted || access == MacOsInputAccess.Denied || access == MacOsInputAccess.Unknown,
      "macOS native input shim returned an invalid access state."
    );
    INativeInputEventSource source = NativeInputEventSourceFactory.CreatePrimary();
    Assert(source.Name == "macos-cgevent-session-v1", "macOS factory did not select CGEvent capture.");
    Assert(!source.UsesExtendedKeyState, "macOS capture enabled Windows extended-key state.");
    Assert(
      source.SnapshotKeyCodes.Contains(128) && source.SnapshotKeyCodes.Contains(159),
      "macOS source omitted mouse button snapshots."
    );
    // Code verification must not install global event taps or request access.
    IntPtr context = library.Create();
    Assert(context != IntPtr.Zero, "CGEvent context allocation failed.");
    Assert(!library.IsRunning(context), "Context installed a tap before Start.");
    Assert(library.TakeFaults(context) == MacOsCaptureFaults.None, "Fresh context contains faults.");
    library.Destroy(context);
    var converter = new MacOsEventTimeConverter(9_007_199_254_740_993UL, 100);
    Assert(
      converter.ToStopwatchTicks(9_007_200_254_740_993UL) == 100 + System.Diagnostics.Stopwatch.Frequency,
      "CGEvent nanosecond clock mapping changed on a long-running host."
    );
    Assert(new MacOsNativeInputEmitter().IsSupported(128), "macOS replay omitted mouse buttons.");
  }

  private static class QuartzProbe
  {
    private const string Quartz = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";

    [DllImport(Quartz)]
    internal static extern IntPtr CGEventCreateSourceFromEvent(IntPtr ev);

    [DllImport(Quartz)]
    internal static extern int CGEventSourceGetSourceStateID(IntPtr source);

    [DllImport(Quartz)]
    internal static extern double CGEventSourceGetLocalEventsSuppressionInterval(IntPtr source);

    [DllImport(Quartz)]
    internal static extern uint CGEventSourceGetLocalEventsFilterDuringSuppressionState(IntPtr source, uint state);

    [DllImport(Quartz)]
    internal static extern ulong CGEventGetFlags(IntPtr ev);

    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    internal static extern void CFRelease(IntPtr value);
  }

  private static void TestMacOsReplayHardwareCoexistence()
  {
    if (!RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
      return;

    const ulong nonCoalesced = 0x100;
    const ulong rightOption = 0x80040;
    const int mouse = MacOsNativeInputKey.MouseButtonBase;
    var flags = new List<ulong>();
    int? replaySourceId = null;
    // Inspect the actual keyboard and mouse events in memory. Never post them.
    var emitter = new MacOsNativeInputEmitter(ev =>
    {
      flags.Add(QuartzProbe.CGEventGetFlags(ev));
      IntPtr source = QuartzProbe.CGEventCreateSourceFromEvent(ev);
      Assert(source != IntPtr.Zero, "Quartz event did not carry a source.");
      try
      {
        // -1 requests a new table. Quartz assigns the table its own ID.
        int id = QuartzProbe.CGEventSourceGetSourceStateID(source);
        Assert(id != 0 && id != 1, "Replay used the combined session or HID state.");
        replaySourceId ??= id;
        Assert(id == replaySourceId, "Replay switched source state mid-batch.");
        Assert(QuartzProbe.CGEventSourceGetLocalEventsSuppressionInterval(source) == 0d, "Local input suppression.");
        for (uint state = 0; state < 2; state++)
          Assert(
            QuartzProbe.CGEventSourceGetLocalEventsFilterDuringSuppressionState(source, state) == 7,
            "Local mouse, keyboard or system events were filtered."
          );
      }
      finally
      {
        QuartzProbe.CFRelease(source);
      }
    });
    try
    {
      var batch = new[]
      {
        new NativeInputEmission(0x3D, true, nativeCode: 0x3D, nativeFlags: rightOption | nonCoalesced),
        new NativeInputEmission(0x31, true, nativeCode: 0x31, nativeFlags: rightOption | nonCoalesced),
        new NativeInputEmission(0x31, false, synthetic: true),
        new NativeInputEmission(0x3D, false, synthetic: true),
        new NativeInputEmission(mouse, true, nativeCode: mouse, nativeFlags: nonCoalesced),
        new NativeInputEmission(mouse, false, synthetic: true),
      };
      Assert(emitter.EmitBatch(batch, 0, batch.Length).Complete(batch.Length), "Quartz failed to prepare a batch.");
      Assert(
        flags.SequenceEqual(new[] { rightOption, rightOption, rightOption, 0UL, 0UL, 0UL }),
        "Replay changed modifier state or restored the recording's mouse coalescing bit."
      );
    }
    finally
    {
      ((IReplayWorkerResource)emitter).ReleaseWorkerResources();
    }
  }

  private static void TestReplayPumpTimingAndBatching()
  {
    var emitter = new CapturingEmitter();
    var scheduler = new ReplayInputScheduler(
      new List<RecordedInput> { Input(0, 10, true), Input(0, 11, true), Input(200, 10, false) }
    );
    using var pump = new ReplayNativeInputPump(scheduler, emitter);

    pump.ResetTo(-20_000, 1d, true);
    Assert(emitter.WaitForBatchCount(2), "High-resolution pump did not emit both timestamps.");
    List<NativeInputEmission[]> batches = emitter.Snapshot();
    Assert(batches[0].Length == 2, "Same-time chord was not emitted as one batch.");
    Assert(batches[0][0].Key == 10 && batches[0][1].Key == 11, "Modifier/chord order changed.");
    Assert(batches[1].Length == 1 && !batches[1][0].Down, "200us key-up was merged or lost.");
  }

  private static void TestReplayEditorTransitionRecoveryClassification()
  {
    var exception = new TypeLoadException("external postfix failed");
    ReplayEditorTransitionResult recovered = ReplayEditorTransition.ClassifyAfterException(false, exception);
    Assert(
      recovered.Recovered && !recovered.Failed,
      "Completed editor transition was not recovered after postfix failure."
    );
    Assert(ReferenceEquals(recovered.Exception, exception), "Recovered editor transition lost the original exception.");

    ReplayEditorTransitionResult failed = ReplayEditorTransition.ClassifyAfterException(true, exception);
    Assert(
      failed.Failed && !failed.Recovered,
      "Editor transition failure was accepted while play mode remained active."
    );
    Assert(
      !ReplayEditorTransition.HasTimedOut(100d, 109.999d, 10d) && ReplayEditorTransition.HasTimedOut(100d, 110d, 10d),
      "Editor transition timeout boundary changed."
    );
  }

  private static void TestReplayRuntimeReadinessGate()
  {
    ReplayRuntimeReadiness ready = ReplayRuntimeReadinessEvaluator.Evaluate(
      true,
      true,
      true,
      true,
      true,
      true,
      true,
      true,
      true,
      true,
      true
    );
    Assert(ready.Ready, "Valid replay runtime was blocked.");

    Assert(
      ReplayRuntimeReadinessEvaluator
        .Evaluate(true, true, false, true, true, false, true, true, true, true, true)
        .Reason == "conductor_inactive",
      "Inactive conductor did not block replay startup."
    );
    Assert(
      ReplayRuntimeReadinessEvaluator.Evaluate(true, true, true, true, true, true, false, true, true, true, true).Reason
        == "editor_not_in_play_mode",
      "Editor replay started outside play mode."
    );
    Assert(
      ReplayRuntimeReadinessEvaluator
        .Evaluate(true, true, true, true, true, false, true, false, true, true, true)
        .Reason == "conductor_timeline_uninitialized",
      "Uninitialized first-frame conductor timeline did not block replay startup."
    );
    Assert(
      ReplayRuntimeReadinessEvaluator
        .Evaluate(true, true, true, true, true, false, true, true, false, true, true)
        .Reason == "song_position_invalid",
      "Non-finite song position did not block replay startup."
    );
    Assert(
      ReplayRuntimeReadinessEvaluator
        .Evaluate(true, true, true, true, true, false, true, true, true, true, false)
        .Reason == "controller_state_not_playback",
      "Non-playback controller state did not block replay startup."
    );
  }

  private static void TestNegativePreRollHeldStateRestore()
  {
    var inputs = new List<RecordedInput>();
    for (int i = 0; i < 32; i++)
      inputs.Add(Input(-4_000_000, 1_000 + i, true));
    inputs.Add(Input(-3_900_000, 2_000, true));
    inputs.Add(Input(-3_800_000, 2_000, false));
    inputs.Add(Input(-3_500_000, 1_000, false));
    inputs.Add(Input(-2_000_000, 1_000, true));

    var emitter = new CapturingEmitter();
    var scheduler = new ReplayInputScheduler(inputs);
    using var pump = new ReplayNativeInputPump(scheduler, emitter);

    pump.ResetTo(-3_000_000, 1d, true);
    Assert(emitter.WaitForBatchCount(1), "Pre-roll held chord was not emitted.");
    NativeInputEmission[] held = emitter.Snapshot()[0];
    Assert(held.Length == 31, "Completed or released pre-roll presses leaked into the held chord.");
    Assert(!held.Any(value => value.Key == 1_000), "A key released before pre-roll startup was restored.");
    Assert(!held.Any(value => value.Key == 2_000), "A completed pre-roll press was replayed as held.");

    pump.Synchronize(-1_000_000, 1d, true);
    Assert(emitter.WaitForBatchCount(2), "Future negative-time re-press was not scheduled.");
    NativeInputEmission[] replayed = emitter.Snapshot()[1];
    Assert(
      replayed.Length == 1 && replayed[0].Key == 1_000 && replayed[0].Down,
      "Negative-time release/re-press ordering changed after state restore."
    );
  }

  private static void TestReplayPumpFocusAndReleaseAll()
  {
    var emitter = new CapturingEmitter();
    var scheduler = new ReplayInputScheduler(new List<RecordedInput> { Input(0, 20, true) });
    using var pump = new ReplayNativeInputPump(scheduler, emitter);

    pump.ResetTo(-20_000, 1d, true);
    Assert(emitter.WaitForBatchCount(1), "Initial held key was not emitted.");
    pump.Synchronize(100_000, 1d, false);
    pump.Synchronize(100_000, 1d, true);
    Assert(emitter.WaitForBatchCount(3), "Focus resume did not restore held state by delta.");
    pump.ReleaseAll();
    Assert(emitter.WaitForBatchCount(4), "Release-all did not release the restored key.");

    List<NativeInputEmission[]> batches = emitter.Snapshot();
    Assert(batches[1].Length == 1 && !batches[1][0].Down, "Focus loss did not release held keys.");
    Assert(batches[2].Length == 1 && batches[2][0].Down, "Focus resume replayed backlog instead of held state.");
    Assert(batches[3].Length == 1 && !batches[3][0].Down, "Release-all emitted an invalid transition.");
  }

  private sealed class ReplayTestFocus : INativeInputFocusGuard, IWorkerForegroundCheck
  {
    internal volatile bool Focused = true;

    public bool IsForegroundTarget(out string reason)
    {
      reason = Focused ? null : "background";
      return Focused;
    }

    public bool IsStable(out string reason) => IsForegroundTarget(out reason);

    public bool IsStillForeground() => Focused;

    public string Describe() => "test";
  }

  private static void TestReplayPlayerBlockedFrames()
  {
    var inputs = new List<RecordedInput>();
    for (int key = 1; key <= 24; key++)
    {
      inputs.Add(Input(key * 2, key, true));
      inputs.Add(Input(key * 2 + 1, key, false));
    }
    inputs.Add(Input(100, 1, true));
    inputs.Add(Input(10_000_000, 1, false));
    var focus = new ReplayTestFocus();
    var emitter = new SweepingEmitter(mouseButton: 99);
    using var player = new ReplayNativeInputPlayer(new ReplayInputScheduler(inputs), emitter, focus);
    player.ResetTo(1_000, 1d);
    Assert(emitter.WaitForBatchCount(2), "Replay did not establish held state.");
    focus.Focused = false;
    for (int frame = 0; frame < 120; frame++)
      Assert(!player.CheckPlaybackFocus(2_000 + frame), "A blocked frame allowed input.");
    Assert(!player.Finished, "A blocked run ended before its last key.");
    player.CheckPlaybackFocus(10_000_000);
    Assert(player.Finished, "An unfocused replay could not reach its endpoint.");
    player.SuspendForFocus();
    player.SkipTo(3_000);
    Assert(!player.Finished, "A blocked seek left the replay at the end.");
    Assert(emitter.WaitForBatchCount(3), "Held key was not released on focus loss.");
    focus.Focused = true;
    player.Tick(4_000, 1d);
    Assert(emitter.WaitForBatchCount(4), "Held state did not resume.");
    var batches = emitter.Snapshot();
    Assert(batches.Count == 4, "Blocked frames queued extra key releases.");
    Assert(
      batches[2].Length == 1 && !batches[2][0].Down && batches[2][0].Key == 1,
      "Blocked frames must release only the key held by replay."
    );
    Assert(batches[3].Length == 1 && batches[3][0].Down, "Resume replayed skipped input.");

    focus.Focused = false;
    player.ResetTo(5_000, 1d);
    Assert(emitter.WaitForBatchCount(5), "A background seek left a key pressed.");
    player.ReleaseAll();
    player.Dispose();
    // The next pump cannot emit before this one has completed its shutdown.
    var next = new CapturingEmitter();
    using var barrier = new ReplayNativeInputPump(new ReplayInputScheduler(inputs), next);
    barrier.ResetTo(6_000, 1d, true);
    Assert(next.WaitForBatchCount(1), "Background shutdown stalled the next replay.");
    batches = emitter.Snapshot();
    Assert(
      batches.Count == 5 && batches[4].Length == 1 && !batches[4][0].Down,
      "A background seek or shutdown swept unheld keys."
    );
  }

  private static void TestReplayWorkerLosesForeground()
  {
    var focus = new ReplayTestFocus();
    var emitter = new CapturingEmitter();
    var inputs = new List<RecordedInput> { Input(0, 1, true), Input(100_000, 2, true), Input(120_000, 2, false) };
    using var pump = new ReplayNativeInputPump(new ReplayInputScheduler(inputs), emitter, focus);
    pump.ResetTo(0, 1d, true);
    Assert(emitter.WaitForBatchCount(1), "Foreground setup failed.");
    focus.Focused = false;
    Assert(emitter.WaitForBatchCount(2), "Lost foreground without a Unity notification left key held.");
    var released = emitter.Snapshot()[1];
    Assert(
      released.Length == 1 && released[0].Key == 1 && !released[0].Down,
      "The worker sent input to the new foreground window."
    );
  }

  private static void TestReplayStopsWithoutHeartbeats()
  {
    var emitter = new CapturingEmitter();
    var inputs = new List<RecordedInput> { Input(0, 1, true), Input(500_000, 2, true), Input(600_000, 2, false) };
    using var pump = new ReplayNativeInputPump(new ReplayInputScheduler(inputs), emitter);
    pump.ResetTo(0, 1d, true);
    Assert(emitter.WaitForBatchCount(2), "The worker did not release keys when Unity stopped ticking.");
    var released = emitter.Snapshot()[1];
    Assert(
      released.Length == 1 && released[0].Key == 1 && !released[0].Down,
      "The worker injected a later key using stale focus."
    );
    pump.Synchronize(800_000, 1d, true);
    Assert(emitter.WaitForBatchCount(3), "The worker failed to reanchor after a stall.");
    var resumed = emitter.Snapshot()[2];
    Assert(resumed.Length == 1 && resumed[0].Key == 1 && resumed[0].Down, "The worker replayed the stalled interval.");
  }

  private static void TestReplayPumpPauseSuspendsAndResumes()
  {
    var emitter = new CapturingEmitter();
    var scheduler = new ReplayInputScheduler(
      new List<RecordedInput> { Input(0, 25, true), Input(1_000_000, 25, false) }
    );
    using var pump = new ReplayNativeInputPump(scheduler, emitter);

    pump.ResetTo(100_000, 1d, true);
    Assert(emitter.WaitForBatchCount(1), "Pause setup did not restore the held key.");
    pump.SuspendAt(100_000);
    Assert(emitter.WaitForBatchCount(2), "Pause did not release the held key.");
    Thread.Sleep(30);
    Assert(emitter.Snapshot().Count == 2, "Native input advanced while replay playback was paused.");

    pump.Synchronize(100_000, 1d, true);
    Assert(emitter.WaitForBatchCount(3), "Resume did not restore the held state at the paused timestamp.");
    List<NativeInputEmission[]> batches = emitter.Snapshot();
    Assert(batches[0].Length == 1 && batches[0][0].Down, "Pause setup did not emit key-down.");
    Assert(batches[1].Length == 1 && !batches[1][0].Down, "Pause did not emit key-up.");
    Assert(batches[2].Length == 1 && batches[2][0].Down, "Resume did not restore key-down.");
  }

  // A seek or pause releases every key the recording uses, held or not, as the replay's own
  // (synthetic) events; mouse buttons are left alone, and focus loss releases only held keys.
  private static void TestReplayPumpSeekReleasesEveryRecordedKey()
  {
    var emitter = new SweepingEmitter(mouseButton: 99);
    var scheduler = new ReplayInputScheduler(
      new List<RecordedInput>
      {
        Input(0, 40, true),
        Input(10_000, 40, false),
        Input(20_000, 41, true),
        Input(30_000, 41, false),
        Input(40_000, 99, true),
        Input(50_000, 99, false),
        Input(60_000, 42, true),
        Input(2_000_000, 42, false),
      }
    );
    using var pump = new ReplayNativeInputPump(scheduler, emitter);

    pump.ResetTo(100_000, 1d, true);
    Assert(emitter.WaitForBatchCount(2), "Seeking did not release the recorded keys and restore the held one.");
    pump.SuspendAt(100_000);
    Assert(emitter.WaitForBatchCount(4), "Pausing did not release every other key and then the held key.");
    for (int i = 0; i < 120; i++)
      pump.SuspendAt(100_001 + i);
    pump.SuspendAt(2_000_001);
    Assert(SpinWait.SpinUntil(() => pump.Finished, 1000), "Scrubbing did not reach the last key-up.");
    Assert(emitter.Snapshot().Count == 4, "Scrubbing while paused repeated the key sweep.");
    pump.ResetTo(100_000, 1d, true);
    Assert(emitter.WaitForBatchCount(6), "Resuming did not sweep before restoring the held key.");
    pump.Synchronize(100_000, 1d, false);
    Assert(emitter.WaitForBatchCount(7), "Focus loss did not release the held key.");
    Thread.Sleep(30);

    List<NativeInputEmission[]> batches = emitter.Snapshot();
    Assert(batches.Count == 7, "Focus loss released keys the replay does not hold.");
    Assert(
      batches[0].Length == 3 && batches[0].All(e => !e.Down && e.Synthetic) && !batches[0].Any(e => e.Key == 99),
      "The seek's sweep was not three synthetic key-ups without the mouse button."
    );
    Assert(
      batches[1].Length == 1 && batches[1][0].Key == 42 && batches[1][0].Down && batches[1][0].Synthetic,
      "The key held at the target was not restored as a synthetic press."
    );
    Assert(
      batches[2].Length == 2 && batches[2].All(e => !e.Down && e.Synthetic && (e.Key == 40 || e.Key == 41)),
      "The pause's sweep did not release the keys that were not held."
    );
    Assert(
      batches[3].Length == 1 && batches[3][0].Key == 42 && !batches[3][0].Down && batches[3][0].Synthetic,
      "The pause did not release the held key once, after the sweep."
    );
    Assert(
      batches[6].Length == 1 && batches[6][0].Key == 42 && !batches[6][0].Down,
      "Focus loss released more than the held key."
    );
  }

  // A release the replay makes itself carries the modifier state as it is, not the press's flags.
  private static void TestMacOsSyntheticModifierFlags()
  {
    const ulong alternate = 0x00080000;
    const ulong leftAlt = 0x20;
    const ulong rightAlt = 0x40;
    const ulong nonCoalesced = 0x100;
    const int rightOption = 0x3D;
    const int leftOption = 0x3A;

    ulong pressed = MacOsNativeInputEmitter.SyntheticFlags(nonCoalesced, rightOption, true);
    Assert(pressed == (nonCoalesced | alternate | rightAlt), "Pressing Right Option did not set its flags.");
    ulong released = MacOsNativeInputEmitter.SyntheticFlags(pressed, rightOption, false);
    Assert(released == nonCoalesced, "Releasing Right Option left Option down.");
    ulong both = alternate | leftAlt | rightAlt;
    Assert(
      MacOsNativeInputEmitter.SyntheticFlags(both, rightOption, false) == (alternate | leftAlt),
      "Releasing one Option cleared the other's."
    );
    Assert(
      MacOsNativeInputEmitter.SyntheticFlags(both, leftOption, false) == (alternate | rightAlt),
      "Releasing Left Option cleared Right Option's."
    );
    Assert(
      MacOsNativeInputEmitter.SyntheticFlags(pressed, 0x31, false) == pressed,
      "Releasing Space changed the modifier flags."
    );
    Assert(
      MacOsNativeInputEmitter.SyntheticFlags(0x00010000, 0x39, false) == 0x00010000,
      "A synthetic Caps Lock event changed the lock state."
    );

    // A lone up for a modifier that is not held flipped it on; the sweep leaves modifiers alone.
    var emitter = new MacOsNativeInputEmitter();
    Assert(emitter.CanReleaseUnheld(0x31), "The sweep skipped Space.");
    Assert(!emitter.CanReleaseUnheld(rightOption), "The sweep releases Right Option while it is not held.");
    Assert(!emitter.CanReleaseUnheld(0x3E), "The sweep releases Right Control while it is not held.");
    Assert(!emitter.CanReleaseUnheld(0x39), "The sweep releases Caps Lock.");
    Assert(!emitter.CanReleaseUnheld(MacOsNativeInputKey.MouseButtonBase), "The sweep releases a mouse button.");
  }

  private static void TestReplayPumpClockJumpPreservesBacklog()
  {
    var emitter = new CapturingEmitter();
    var scheduler = new ReplayInputScheduler(
      new List<RecordedInput> { Input(0, 30, true), Input(10_000, 30, false), Input(20_000, 31, true) }
    );
    using var pump = new ReplayNativeInputPump(scheduler, emitter);

    pump.ResetTo(-1_000_000, 1d, true);
    pump.Synchronize(1_000_000, 1d, true);
    Assert(emitter.WaitForBatchCount(3), "Clock jump did not catch up every overdue transition.");
    List<NativeInputEmission[]> batches = emitter.Snapshot();
    Assert(batches.Count == 3, "Clock jump collapsed overdue transitions into held state.");
    Assert(batches[0][0].Key == 30 && batches[0][0].Down, "Clock catch-up lost the first key-down.");
    Assert(batches[1][0].Key == 30 && !batches[1][0].Down, "Clock catch-up lost the key-up.");
    Assert(batches[2][0].Key == 31 && batches[2][0].Down, "Clock catch-up ordering changed.");
    Assert(pump.Snapshot.StateSeeks == 1, "Clock residual triggered an implicit state seek.");
  }

  private static void TestReplayPumpPartialEmissionRetry()
  {
    var emitter = new PartialEmitter(firstEmissionCount: 1, retryEmissionCount: int.MaxValue);
    var scheduler = new ReplayInputScheduler(
      new List<RecordedInput> { Input(0, 41, true), Input(0, 42, true), Input(0, 43, true) }
    );
    using var pump = new ReplayNativeInputPump(scheduler, emitter);
    pump.ResetTo(-10_000, 1d, true);
    Assert(emitter.WaitForCallCount(2), "Partial native emission was not retried.");
    Assert(SpinWait.SpinUntil(() => pump.Snapshot.Emitted == 3, 1000), "Emission statistics were not published.");
    ReplayNativeInputStats stats = pump.Snapshot;
    Assert(stats.Emitted == 3 && stats.FailedEvents == 0, "Tail retry did not preserve every event.");
    Assert(stats.PartialRetries == 1, "Partial native emission retry was not counted.");
    Assert(emitter.Offsets[0] == 0 && emitter.Offsets[1] == 1, "Partial retry resent an emitted prefix.");
  }

  private static void TestReplayPumpCatchUpYieldBoundary()
  {
    var emitter = new CapturingEmitter();
    var inputs = new List<RecordedInput>();
    for (int i = 0; i < 300; i++)
      inputs.Add(Input(i * 1_000L, i + 1_000, true));
    var scheduler = new ReplayInputScheduler(inputs);
    using var pump = new ReplayNativeInputPump(scheduler, emitter);
    pump.ResetTo(-1_000_000, 1d, true);
    pump.Synchronize(1_000_000, 1d, true);
    Assert(emitter.WaitForBatchCount(300), "Catch-up stopped at the 256-group yield boundary.");
    List<NativeInputEmission[]> batches = emitter.Snapshot();
    Assert(batches.Count == 300, "Catch-up yield boundary lost timestamp groups.");
    for (int i = 0; i < batches.Count; i++)
      Assert(batches[i].Length == 1 && batches[i][0].Key == i + 1_000, "Catch-up yield changed event ordering.");
    Assert(pump.Snapshot.StateSeeks == 1, "Catch-up yield triggered an implicit state seek.");
  }

  private static void TestPreparedReplayDoesNotEmit()
  {
    var emitter = new CapturingEmitter();
    var scheduler = new ReplayInputScheduler(new List<RecordedInput> { Input(0, 40, true) });
    using (var pump = new ReplayNativeInputPump(scheduler, emitter))
    {
      Thread.Sleep(30);
      Assert(emitter.Snapshot().Count == 0, "Prepared pump emitted before it was armed.");
    }

    var context = new ActiveReplayContext { Phase = ReplayPlaybackPhase.Won };
    ReplayRunController.MarkRestartPrepared(context);
    Assert(context.Phase == ReplayPlaybackPhase.Prepared, "Won replay was not returned to Prepared on restart.");
  }

  private static void TestMiddleStartReplayInitializesFromPlayerControl()
  {
    var prepared = new ActiveReplayContext { Phase = ReplayPlaybackPhase.Prepared, RunStarted = false };
    Assert(
      ReplayRunController.ShouldInitializeFromPreRoll(prepared),
      "Prepared middle-start replay was not eligible for pre-roll initialization."
    );
    Assert(
      ReplayRunController.ShouldInitializeFromPlayerControl(prepared),
      "Prepared middle-start replay was not eligible for PlayerControl initialization."
    );

    prepared.RunStarted = true;
    Assert(
      !ReplayRunController.ShouldInitializeFromPlayerControl(prepared),
      "Running replay attempted PlayerControl initialization twice."
    );

    var armed = new ActiveReplayContext { Phase = ReplayPlaybackPhase.Armed, RunStarted = false };
    Assert(
      !ReplayRunController.ShouldInitializeFromPlayerControl(armed),
      "Countdown-armed replay incorrectly used the middle-start fallback."
    );
    Assert(
      !ReplayRunController.ShouldInitializeFromPreRoll(armed),
      "Pre-roll attempted to initialize an already armed replay."
    );
  }

  private static RecordedInput Input(long timeUs, int key, bool down)
  {
    RecordInputFlags flags = RecordInputFlags.Async;
    if (down)
      flags |= RecordInputFlags.Down;
    return new RecordedInput(timeUs, key, flags);
  }

  private static ReplayHitContext Hit(long timeUs, bool isAuto)
  {
    return new ReplayHitContext(
      currentFloorID: 0,
      currAngle: 0d,
      overloadCounter: 0f,
      noFailHit: false,
      isAuto: isAuto,
      nextFloorAuto: false,
      cachedAngle: 0d,
      targetExitAngle: 0d,
      midspinInfiniteMargin: false,
      rdcAuto: false,
      curFreeRoamSection: 0,
      resolvedHitMargin: 0,
      timeUs: timeUs
    );
  }

  private sealed class CapturingEmitter : INativeInputEmitter
  {
    private readonly object _gate = new object();
    private readonly List<NativeInputEmission[]> _batches = new List<NativeInputEmission[]>();

    public bool IsSupported(int key) => key != 27;

    public NativeInputEmitResult EmitBatch(NativeInputEmission[] emissions, int offset, int count)
    {
      var copy = new NativeInputEmission[count];
      Array.Copy(emissions, offset, copy, 0, count);
      lock (_gate)
        _batches.Add(copy);
      return new NativeInputEmitResult(count);
    }

    public bool WaitForBatchCount(int count)
    {
      var timeout = System.Diagnostics.Stopwatch.StartNew();
      while (timeout.ElapsedMilliseconds < 1000)
      {
        lock (_gate)
        {
          if (_batches.Count >= count)
            return true;
        }
        Thread.Sleep(1);
      }
      return false;
    }

    public List<NativeInputEmission[]> Snapshot()
    {
      lock (_gate)
        return new List<NativeInputEmission[]>(_batches);
    }
  }

  // A CapturingEmitter whose key-ups are harmless for keys that are not down, but a mouse button.
  private sealed class SweepingEmitter : INativeInputEmitter, INativeInputUnheldRelease
  {
    private readonly CapturingEmitter _capture = new CapturingEmitter();
    private readonly int _mouseButton;

    public SweepingEmitter(int mouseButton) => _mouseButton = mouseButton;

    public bool IsSupported(int key) => _capture.IsSupported(key);

    public bool CanReleaseUnheld(int key) => IsSupported(key) && key != _mouseButton;

    public NativeInputEmitResult EmitBatch(NativeInputEmission[] emissions, int offset, int count) =>
      _capture.EmitBatch(emissions, offset, count);

    public bool WaitForBatchCount(int count) => _capture.WaitForBatchCount(count);

    public List<NativeInputEmission[]> Snapshot() => _capture.Snapshot();
  }

  private sealed class PartialEmitter : INativeInputEmitter
  {
    private readonly object _gate = new object();
    private readonly int _firstEmissionCount;
    private readonly int _retryEmissionCount;
    private int _calls;
    public readonly List<int> Offsets = new List<int>();

    public PartialEmitter(int firstEmissionCount, int retryEmissionCount)
    {
      _firstEmissionCount = firstEmissionCount;
      _retryEmissionCount = retryEmissionCount;
    }

    public bool IsSupported(int key) => true;

    public NativeInputEmitResult EmitBatch(NativeInputEmission[] emissions, int offset, int count)
    {
      lock (_gate)
      {
        Offsets.Add(offset);
        int allowed = _calls++ == 0 ? _firstEmissionCount : _retryEmissionCount;
        return new NativeInputEmitResult(Math.Min(count, allowed), allowed >= count ? 0 : 5);
      }
    }

    public bool WaitForCallCount(int count)
    {
      var timeout = System.Diagnostics.Stopwatch.StartNew();
      while (timeout.ElapsedMilliseconds < 1000)
      {
        lock (_gate)
        {
          if (_calls >= count)
            return true;
        }
        Thread.Sleep(1);
      }
      return false;
    }
  }
}
