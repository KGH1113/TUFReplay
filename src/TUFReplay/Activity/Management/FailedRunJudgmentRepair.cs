using System;
using System.Collections.Generic;
using System.IO;
using TUFReplay.Activity.Models;
using TUFReplay.Activity.Repositories;
using TUFReplay.Activity.Tracking;
using TUFReplay.Replay.Models;
using TUFReplay.Replay.Playback;
using TUFReplay.Replay.Timeline;
using TUFReplay.Shared.Threading;

namespace TUFReplay.Activity.Management;

/// <summary>
/// Rebuilds the judgments of failed runs saved with none. Builds that recorded the fail screen
/// before this fix saved a failed run on retry, after ADOFAI had reset its margin tracker for the
/// next attempt, so the run read 0 judgments and 100% X-Accuracy. Its hit contexts still hold
/// every judgment. A failed run with a hit always counts one, so the rows are found by their
/// values: a pass after the repair finds nothing, and runs saved by an older build are repaired
/// at the next start.
/// </summary>
public static class FailedRunJudgmentRepair
{
  private const int BatchSize = 100;

  /// <summary>Starts a pass on the thread pool once ADOFAI is not judging input.</summary>
  public static void Schedule() => GameplayIdleGate.Run(RunScheduledPass);

  /// <summary>Repairs every affected run now; returns how many changed.</summary>
  internal static int RepairAll()
  {
    List<string> runIds = RunRepository.ListFailedRunsWithoutJudgments();
    int repaired = 0;
    for (int start = 0; start < runIds.Count; start += BatchSize)
      repaired += RepairBatch(runIds, start);
    return repaired;
  }

  private static void RunScheduledPass()
  {
    try
    {
      List<string> runIds = RunRepository.ListFailedRunsWithoutJudgments();
      if (runIds.Count > 0)
        Continue(runIds, 0, 0);
    }
    catch (Exception exception)
    {
      LogFailure(exception);
    }
  }

  // A new attempt can start while the pass runs; the rest waits until ADOFAI stops judging.
  private static void Continue(List<string> runIds, int start, int repaired)
  {
    while (start < runIds.Count)
    {
      if (GameplayIdleGate.IsJudging)
      {
        int resumeAt = start;
        int repairedSoFar = repaired;
        GameplayIdleGate.Run(() => ContinueScheduled(runIds, resumeAt, repairedSoFar));
        return;
      }
      repaired += RepairBatch(runIds, start);
      start += BatchSize;
    }

    Main.Instance?.Log(
      "[Activity] Rebuilt judgments of failed runs saved without them. repaired=" + repaired + ", found=" + runIds.Count
    );
    if (repaired > 0)
      ActivityChanges.Notify();
  }

  private static void ContinueScheduled(List<string> runIds, int start, int repaired)
  {
    try
    {
      Continue(runIds, start, repaired);
    }
    catch (Exception exception)
    {
      LogFailure(exception);
    }
  }

  private static int RepairBatch(List<string> runIds, int start)
  {
    List<string> batch = runIds.GetRange(start, Math.Min(BatchSize, runIds.Count - start));
    var rebuilt = new List<RebuiltRunJudgments>(batch.Count);
    foreach (StoredJudgmentTimelineSource source in RunRepository.GetJudgmentTimelineSources(batch))
      if (TryRebuild(source, out RebuiltRunJudgments run))
        rebuilt.Add(run);
    return RunRepository.SetMissingFailedRunJudgments(rebuilt);
  }

  private static bool TryRebuild(StoredJudgmentTimelineSource source, out RebuiltRunJudgments run)
  {
    run = null;
    List<ReplayHitContext> hits;
    try
    {
      hits = ReplayHitContextParser.Parse(source.HitContextCsv);
    }
    catch (InvalidDataException)
    {
      return false;
    }

    JudgmentCounts counts = RunJudgmentTally.Count(hits, source.JudgmentSystem);
    // Hits ADOFAI counted under no judgment column (Multipress, OverPress, Midspin) leave
    // nothing to show; the row keeps its values.
    if (RunJudgmentTally.IsEmpty(counts))
      return false;
    run = new RebuiltRunJudgments
    {
      RunId = source.Id,
      Counts = counts,
      XAccuracy = RunJudgmentTally.XAccuracy(hits, source.JudgmentSystem),
    };
    return true;
  }

  private static void LogFailure(Exception exception) =>
    Main.Instance?.Log("[Activity] Rebuilding judgments of failed runs stopped. error=" + exception.Message);
}
