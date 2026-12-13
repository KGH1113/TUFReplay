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
