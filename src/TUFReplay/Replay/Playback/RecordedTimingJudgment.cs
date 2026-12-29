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

  // A seek adds the old hits directly to the running game's tracker. Modern builds
  // split Perfect (3) into PerfectMinus, XPerfect and PerfectPlus (3..5). This also
  // moves the non-timing entries Multipress, FailMiss, FailOverload and Auto by two.
  internal static int TrackerIndex(int value, RunJudgmentSystem recorded, bool modern)
  {
    bool recordedModern = recorded != RunJudgmentSystem.Legacy;
    if (recordedModern == modern || value < 3)
      return value;
    if (value > (recordedModern ? 12 : 10))
      return -1;
    if (modern)
      return value == 3 ? 4 : value + 2;
    return value <= 5 ? 3 : value - 2;
  }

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
