using TUFReplay.Replay.Sessions;
using TUFReplay.Replay.Timeline;
using TUFReplay.Replay.Transport;
using static TestFixture;

// The timeline covers the clear or fail screen up to the recorded editor return or retry, and the
// replay's real clock there stands still while the game is paused.
internal static class ReplayTimelineRangeSuite
{
  internal static void RunAll()
  {
    TestRunEndAndDuration();
    TestMoveClassification();
    TestRealTimeClockPauses();
    Console.WriteLine("TUFReplay replay timeline range tests passed.");
  }

  private static void TestRunEndAndDuration()
  {
    // A clear: the run ends at the clear, the timeline at the editor return after the clear screen.
    Assert(ReplayTimelineRange.RunEndUs("cleared", 60_000_000L, null, 75_000_000L) == 60_000_000L, "Clear end.");
    Assert(
      ReplayTimelineRange.DurationUs("cleared", 60_000_000L, null, 75_000_000L, 75_000_000L) == 75_000_000L,
      "The clear screen is on the timeline."
    );
    // A clear recorded without its screen ends at the clear.
    Assert(
      ReplayTimelineRange.DurationUs("cleared", 60_000_000L, null, 59_000_000L, null) == 60_000_000L,
      "A clear without its screen ends at the clear."
    );

    // A death: the replay's own end is the death; the fail screen follows until the retry.
    Assert(ReplayTimelineRange.RunEndUs("failed", null, 30_000_000L, 30_000_000L) == 30_000_000L, "Death end.");
    Assert(
      ReplayTimelineRange.DurationUs("failed", null, 30_000_000L, 30_000_000L, 34_500_000L) == 34_500_000L,
      "The fail screen is on the timeline."
    );
    Assert(
      ReplayTimelineRange.DurationUs("failed", null, 30_000_000L, 30_000_000L, null) == 30_000_000L,
      "An older death without its screen ends at the death."
    );

    // An editor return during the run has no screen after it.
    Assert(ReplayTimelineRange.RunEndUs("aborted", null, null, 12_000_000L) == 12_000_000L, "Abort end.");
    Assert(
      ReplayTimelineRange.DurationUs("aborted", null, null, 12_000_000L, 12_000_000L) == 12_000_000L,
      "An abort ends at the editor return."
    );
  }

  private static void TestMoveClassification()
  {
    const long runEnd = 60_000_000L;
    Assert(ReplayTimelineRange.Classify(10_000_000L, runEnd, false) == ReplayTimelineMove.WithinRun, "Run to run.");
    Assert(ReplayTimelineRange.Classify(runEnd, runEnd, false) == ReplayTimelineMove.IntoRunEnd, "Run to clear.");
    Assert(
      ReplayTimelineRange.Classify(65_000_000L, runEnd, true) == ReplayTimelineMove.WithinRunEnd,
      "Clear screen to clear screen."
    );
    Assert(
      ReplayTimelineRange.Classify(runEnd - 1L, runEnd, true) == ReplayTimelineMove.BackIntoRun,
      "Clear screen back into the run."
    );
    Assert(
      ReplayTimelineRange.LeadInStartUs(runEnd) == runEnd - ReplayTimelineRange.RunEndLeadInUs,
      "The run's last moment plays before its end."
    );
    Assert(ReplayTimelineRange.LeadInStartUs(100_000L) == 0L, "The last moment starts at the run start at most.");

    // Up to the clear replay time is song time; after it the song plays on at its pitch in real time.
    Assert(ReplayTimelineRange.SongTimeUs(30_000_000L, runEnd, 1.5d) == 30_000_000d, "Song time in the run.");
    Assert(ReplayTimelineRange.SongTimeUs(runEnd, runEnd, 1.5d) == runEnd, "Song time at the clear.");
    Assert(
      ReplayTimelineRange.SongTimeUs(runEnd + 2_000_000L, runEnd, 1.5d) == runEnd + 3_000_000d,
      "Song time on the clear screen follows the pitch."
    );
    Assert(
      ReplayTimelineRange.SongTimeUs(runEnd + 2_000_000L, null, 1.5d) == runEnd + 2_000_000d,
      "Without a clear replay time stays song time."
    );
  }

  private static void TestRealTimeClockPauses()
  {
    var context = new ActiveReplayContext
    {
      RealTimeClockStarted = true,
      RealTimeClockStartTimeUs = 60_000_000L,
      RealTimeClockStartedAt = 100d,
    };
    Assert(ReplayClock.RealTimeNowUs(context, 102d, paused: false) == 62_000_000L, "The clock runs in real time.");
    Assert(ReplayClock.RealTimeNowUs(context, 103d, paused: true) == 63_000_000L, "A pause stops the clock there.");
    Assert(ReplayClock.RealTimeNowUs(context, 110d, paused: true) == 63_000_000L, "The paused clock stands still.");
    Assert(ReplayClock.RealTimeNowUs(context, 111d, paused: false) == 63_000_000L, "The clock goes on from the pause.");
    Assert(ReplayClock.RealTimeNowUs(context, 112.5d, paused: false) == 64_500_000L, "And runs again.");

    ReplayClock.HoldRealTimeClock(context, 70_000_000L);
    Assert(ReplayClock.RealTimeNowUs(context, 120d, paused: true) == 70_000_000L, "A held clock reads the hold.");
    Assert(ReplayClock.RealTimeNowUs(context, 121d, paused: false) == 70_000_000L, "It goes on from the hold.");
    Assert(ReplayClock.RealTimeNowUs(context, 122d, paused: false) == 71_000_000L, "And runs from there.");

    ReplayClock.MoveRealTimeClock(context, 65_000_000L, 130d, paused: false);
    Assert(ReplayClock.RealTimeNowUs(context, 131d, paused: false) == 66_000_000L, "A move runs on from its time.");
    ReplayClock.MoveRealTimeClock(context, 61_000_000L, 140d, paused: true);
    Assert(ReplayClock.RealTimeNowUs(context, 145d, paused: true) == 61_000_000L, "A paused move waits there.");
    Assert(ReplayClock.RealTimeNowUs(context, 146d, paused: false) == 61_000_000L, "And goes on from there.");

    var stopped = new ActiveReplayContext { RealTimeClockStartTimeUs = 5L };
    ReplayClock.HoldRealTimeClock(stopped, 9L);
    ReplayClock.MoveRealTimeClock(stopped, 9L, 1d, paused: true);
    Assert(!stopped.RealTimeClockHeld && stopped.RealTimeClockStartTimeUs == 5L, "The song clock is left alone.");
  }
}
