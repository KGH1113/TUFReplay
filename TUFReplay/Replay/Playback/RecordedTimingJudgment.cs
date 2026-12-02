using TUFReplay.Activity.Models;

namespace TUFReplay.Replay.Playback;

/// <summary>
/// The name of the timing judgment a hit context saved, read in the HitMargin numbering of the
/// ADOFAI build that recorded it. Legacy builds number judgments differently from modern ones, so
/// the replay finds the judgment in the running build by this name.
/// </summary>
internal static class RecordedTimingJudgment
{
  private static readonly string[] ModernNames =
  {
    "TooEarly",
    "VeryEarly",
    "EarlyPerfect",
    "PerfectMinus",
    "XPerfect",
    "PerfectPlus",
    "LatePerfect",
    "VeryLate",
    "TooLate",
  };

  private static readonly string[] LegacyNames =
  {
    "TooEarly",
    "VeryEarly",
    "EarlyPerfect",
    "Perfect",
    "LatePerfect",
    "VeryLate",
    "TooLate",
  };

  internal static int MaxCount => ModernNames.Length;

  /// <summary>
  /// Null for judgments that do not come from the key press timing, such as Midspin, Auto,
  /// Multipress, a miss or an overload.
  /// </summary>
  internal static string Name(int recordedMargin, RunJudgmentSystem judgmentSystem)
  {
    string[] names = judgmentSystem == RunJudgmentSystem.Legacy ? LegacyNames : ModernNames;
    return recordedMargin >= 0 && recordedMargin < names.Length ? names[recordedMargin] : null;
  }
}
