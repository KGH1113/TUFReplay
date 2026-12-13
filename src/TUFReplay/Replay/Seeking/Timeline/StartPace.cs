using System;

namespace TUFReplay.Replay.Seeking.Timeline;

// How long each part of a replay's start takes, per unit of the bake's work (scheduled effects,
// landings, judgment and key effects), so the start's progress bar can share itself out by time.
// The first start of a session uses rough figures from a heavy level; every finished start then
// teaches it this machine's pace.
internal static class StartPace
{
  internal const int Effects = 0;
  internal const int Indexing = 1;
  internal const int Collecting = 2;
  internal const int Rewinding = 3;
  internal const int Starting = 4;
  internal const int PartCount = 5;

  private static readonly string[] Names = { "effects", "index", "collect", "rewind", "start" };

  // Milliseconds per unit; rough first guesses, replaced as starts finish.
  private static readonly double[] MsPerUnit = { 0.1d, 0.02d, 0.015d, 0.005d, 0.03d };

  internal static string Name(int part) => Names[part];

  internal static int PartOf(TimelineBake.Stage stage)
  {
    switch (stage)
    {
      case TimelineBake.Stage.Effects:
        return Effects;
      case TimelineBake.Stage.Indexing:
        return Indexing;
      case TimelineBake.Stage.Collecting:
        return Collecting;
      case TimelineBake.Stage.Rewinding:
        return Rewinding;
      default:
        return Starting;
    }
  }

  internal static double Expected(int part, int units) => MsPerUnit[part] * Math.Max(1, units);

  // Where the bar stands when the part is this far along, 0 to 1.
  internal static float At(int part, double fraction, int units)
  {
    double total = 0d;
    double before = 0d;
    for (int p = 0; p < PartCount; p++)
    {
      double expected = Expected(p, units);
      total += expected;
      if (p < part)
        before += expected;
    }
    if (!(total > 0d))
      return 0f;
    double clamped = Math.Max(0d, Math.Min(1d, fraction));
    return (float)((before + Expected(part, units) * clamped) / total);
  }

  internal static float Before(int part, int units) => At(part, 0d, units);

  // Halfway to what this start measured, so one odd start does not swing the next bar much.
  internal static void Learn(double[] measuredMs, int units)
  {
    if (units <= 0 || measuredMs == null)
      return;
    for (int p = 0; p < PartCount && p < measuredMs.Length; p++)
    {
      double measured = measuredMs[p];
      if (measured > 0d && !double.IsInfinity(measured))
        MsPerUnit[p] = (MsPerUnit[p] + measured / units) / 2d;
    }
  }
}
