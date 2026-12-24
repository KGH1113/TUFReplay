using TUFReplay.Activity.Models;
using TUFReplay.Replay.Playback;
using static TestFixture;

internal static class ReplayHitMarginSuite
{
  internal static void RunAll()
  {
    NamesModernTimingJudgments();
    NamesLegacyTimingJudgments();
    LeavesOtherJudgmentsToTheGame();
    MapsJudgmentsToTheRunningBuildAfterSeek();
  }

  private static void MapsJudgmentsToTheRunningBuildAfterSeek()
  {
    const RunJudgmentSystem legacy = RunJudgmentSystem.Legacy;
    const RunJudgmentSystem modern = RunJudgmentSystem.ModernCompetitive;
    int[] legacyToModern = { 0, 1, 2, 4, 6, 7, 8, 9, 10, 11, 12 };
    for (int i = 0; i < legacyToModern.Length; i++)
    {
      int mapped = RecordedTimingJudgment.TrackerIndex(i, legacy, true);
      Assert(mapped == legacyToModern[i], "Legacy judgment " + i + " was misplaced after a seek.");
      Assert(RecordedTimingJudgment.TrackerIndex(mapped, modern, false) == i, "Round-trip changed judgment " + i);
      Assert(RecordedTimingJudgment.TrackerIndex(i, legacy, false) == i, "A legacy replay changed on a legacy build.");
    }
    foreach (int perfect in new[] { 3, 4, 5 })
      Assert(RecordedTimingJudgment.TrackerIndex(perfect, modern, false) == 3, "Legacy has one Perfect bin.");
    Assert(RecordedTimingJudgment.TrackerIndex(14, modern, false) == -1, "A missing Midspin must not score.");
    Assert(RecordedTimingJudgment.TrackerIndex(14, modern, true) == 14, "Modern Midspin was lost.");
  }

  private static void NamesModernTimingJudgments()
  {
    foreach (RunJudgmentSystem system in new[] { RunJudgmentSystem.ModernCompetitive, RunJudgmentSystem.ModernClassic })
    {
      Assert(RecordedTimingJudgment.Name(0, system) == "TooEarly", "Modern 0 should be TooEarly.");
      Assert(RecordedTimingJudgment.Name(4, system) == "XPerfect", "Modern 4 should be XPerfect.");
      Assert(RecordedTimingJudgment.Name(7, system) == "VeryLate", "Modern 7 should be VeryLate.");
      Assert(RecordedTimingJudgment.Name(8, system) == "TooLate", "Modern 8 should be TooLate.");
    }
  }

  private static void NamesLegacyTimingJudgments()
  {
    Assert(RecordedTimingJudgment.Name(3, RunJudgmentSystem.Legacy) == "Perfect", "Legacy 3 should be Perfect.");
    Assert(RecordedTimingJudgment.Name(5, RunJudgmentSystem.Legacy) == "VeryLate", "Legacy 5 should be VeryLate.");
    Assert(RecordedTimingJudgment.Name(6, RunJudgmentSystem.Legacy) == "TooLate", "Legacy 6 should be TooLate.");
  }

  private static void LeavesOtherJudgmentsToTheGame()
  {
    // Modern 9 Multipress, 10 FailMiss, 11 FailOverload, 14 Midspin; legacy 7 Multipress, 10 Auto.
    foreach (int margin in new[] { -1, 9, 10, 11, 14 })
      Assert(
        RecordedTimingJudgment.Name(margin, RunJudgmentSystem.ModernCompetitive) == null,
        "Modern judgment " + margin + " does not come from timing."
      );
    foreach (int margin in new[] { 7, 8, 9, 10 })
      Assert(
        RecordedTimingJudgment.Name(margin, RunJudgmentSystem.Legacy) == null,
        "Legacy judgment " + margin + " does not come from timing."
      );
  }
}
