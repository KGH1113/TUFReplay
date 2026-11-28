using System;
using System.Collections.Generic;
using TUFReplay.Activity.Models;
using TUFReplay.Replay.Playback;

namespace TUFReplay.Replay.Timeline;

/// <summary>
/// A saved run's judgment counts and X-Accuracy, rebuilt from its hit contexts. Each hit context
/// holds the one judgment ADOFAI's margin tracker counted for that hit, and the tracker starts
/// empty at every editor play, so the totals are what the game showed for the run.
/// </summary>
internal static class RunJudgmentTally
{
  // ADOFAI's HitMarginHelper.PlayerHitMarginWeights by HitMargin value, for builds with the
  // modern judgment system. Null marks values that are not player hits (Multipress, Auto,
  // OverPress, Midspin). Legacy builds number and weigh judgments differently.
  private static readonly double?[] ModernXAccuracyWeights =
  {
    0.2, // TooEarly
    0.4, // VeryEarly
    0.75, // EarlyPerfect
    1.0, // PerfectMinus
    1.0, // XPerfect
    1.0, // PerfectPlus
    0.75, // LatePerfect
    0.4, // VeryLate
    0.2, // TooLate
    null, // Multipress
    0.0, // FailMiss
    0.0, // FailOverload
    null, // Auto
    null, // OverPress
    null, // Midspin
    0.2, // FailedFloor
  };

  private const int ModernFailedFloor = 15;

  /// <summary>Counts each judgment the way the recorder reads them from the margin tracker.</summary>
  internal static JudgmentCounts Count(IReadOnlyList<ReplayHitContext> hits, RunJudgmentSystem judgmentSystem)
  {
    var counts = new JudgmentCounts();
    for (int i = 0; i < hits.Count; i++)
    {
      if (
        !ReplayTimelineJudgmentMath.TryMapHitMarginValue(
          hits[i].ResolvedHitMargin,
          judgmentSystem,
          out ReplayTimelineJudgmentKind kind
        )
      )
        continue;
      switch (kind)
      {
        case ReplayTimelineJudgmentKind.Overload:
          counts.Overload++;
          break;
        case ReplayTimelineJudgmentKind.TooEarly:
          counts.TooEarly++;
          break;
        case ReplayTimelineJudgmentKind.Early:
          counts.Early++;
          break;
        case ReplayTimelineJudgmentKind.EarlyPerfect:
          counts.EarlyPerfect++;
          break;
        // The competitive system has no plain Perfect; the recorder counts Auto as an X-Perfect there.
        case ReplayTimelineJudgmentKind.Perfect when judgmentSystem == RunJudgmentSystem.ModernCompetitive:
        case ReplayTimelineJudgmentKind.XPerfect:
          counts.XPerfect++;
          break;
        case ReplayTimelineJudgmentKind.Perfect:
          counts.Perfect++;
          break;
        case ReplayTimelineJudgmentKind.PerfectMinus:
          counts.PerfectMinus++;
          break;
        case ReplayTimelineJudgmentKind.PerfectPlus:
          counts.PerfectPlus++;
          break;
        case ReplayTimelineJudgmentKind.LatePerfect:
          counts.LatePerfect++;
          break;
        case ReplayTimelineJudgmentKind.Late:
          counts.Late++;
          break;
        case ReplayTimelineJudgmentKind.TooLate:
          counts.TooLate++;
          break;
        case ReplayTimelineJudgmentKind.Miss:
          counts.Miss++;
          break;
      }
    }
    return counts;
  }

  /// <summary>
  /// ADOFAI's editor X-Accuracy: the weighted player hits over their count plus FailedFloor. Null
  /// for legacy builds and for a run without player hits, where the game has no number either.
  /// </summary>
  internal static float? XAccuracy(IReadOnlyList<ReplayHitContext> hits, RunJudgmentSystem judgmentSystem)
  {
    if (judgmentSystem == RunJudgmentSystem.Legacy)
      return null;

    double weighted = 0d;
    int playerHits = 0;
    int failedFloors = 0;
    for (int i = 0; i < hits.Count; i++)
    {
      int margin = hits[i].ResolvedHitMargin;
      if (margin < 0 || margin >= ModernXAccuracyWeights.Length || ModernXAccuracyWeights[margin] is not double weight)
        continue;
      weighted += weight;
      playerHits++;
      if (margin == ModernFailedFloor)
        failedFloors++;
    }

    int denominator = playerHits + failedFloors;
    if (denominator == 0)
      return null;
    return Math.Max(0f, Math.Min(1f, (float)(weighted / denominator)));
  }

  internal static bool IsEmpty(JudgmentCounts counts) =>
    counts.Overload == 0
    && counts.TooEarly == 0
    && counts.Early == 0
    && counts.EarlyPerfect == 0
    && counts.Perfect == 0
    && counts.PerfectMinus == 0
    && counts.XPerfect == 0
    && counts.PerfectPlus == 0
    && counts.LatePerfect == 0
    && counts.Late == 0
    && counts.TooLate == 0
    && counts.Miss == 0;
}
