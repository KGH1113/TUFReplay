using Microsoft.Data.Sqlite;
using TUFReplay.Activity.Management;
using TUFReplay.Activity.Migrations;
using TUFReplay.Activity.Models;
using TUFReplay.Activity.Repositories;
using TUFReplay.Replay.Models;
using TUFReplay.Replay.Playback;
using TUFReplay.Replay.Timeline;
using TUFReplay.Shared.Database;
using static TestFixture;

// Failed runs saved without judgments are rebuilt from their hit contexts. Saving the judgments of
// the death needs ADOFAI's margin tracker, which these tests do not load.
internal static class FailedRunJudgmentSuite
{
  // Modern margins: 0 TooEarly, 1 Early, 2 EarlyPerfect, 3 Perfect-, 4 X-Perfect, 5 Perfect+,
  // 6 LatePerfect, 7 Late, 8 TooLate, 9 Multipress, 10 Miss, 11 Overload, 12 Auto, 15 FailedFloor.
  internal static void RunAll(string root)
  {
    CountsLikeTheRecorder();
    ComputesEditorXAccuracy();
    RebuildsFailedRunsSavedWithoutJudgments(root);
  }

  private static void CountsLikeTheRecorder()
  {
    JudgmentCounts competitive = RunJudgmentTally.Count(
      Hits(0, 1, 2, 3, 4, 4, 5, 6, 7, 8, 10, 11, 12, 9, 15),
      RunJudgmentSystem.ModernCompetitive
    );
    Assert(
      competitive.TooEarly == 1
        && competitive.Early == 1
        && competitive.EarlyPerfect == 1
        && competitive.PerfectMinus == 1
        && competitive.XPerfect == 3
        && competitive.PerfectPlus == 1
        && competitive.Perfect == 0
        && competitive.LatePerfect == 1
        && competitive.Late == 1
        && competitive.TooLate == 1
        && competitive.Miss == 1
        && competitive.Overload == 1,
      "Competitive judgments were not counted like the recorder counts them (Auto as X-Perfect)."
    );

    JudgmentCounts classic = RunJudgmentTally.Count(Hits(3, 4, 5, 12, 6), RunJudgmentSystem.ModernClassic);
    Assert(
      classic.Perfect == 4 && classic.LatePerfect == 1 && classic.XPerfect == 0 && classic.PerfectMinus == 0,
      "Classic Perfect-, X-Perfect, Perfect+ and Auto should all count as Perfect."
    );

    // Legacy margins: 3 Perfect, 4 LatePerfect, 8 Miss, 9 Overload, 10 Auto.
    JudgmentCounts legacy = RunJudgmentTally.Count(Hits(3, 10, 4, 8, 9), RunJudgmentSystem.Legacy);
    Assert(
      legacy.Perfect == 2 && legacy.LatePerfect == 1 && legacy.Miss == 1 && legacy.Overload == 1,
      "Legacy judgments were not counted with the legacy numbering."
    );
    Console.WriteLine("PASS hit contexts count judgments like the recorder in every judgment system");
  }

  private static void ComputesEditorXAccuracy()
  {
    float? accuracy = RunJudgmentTally.XAccuracy(Hits(4, 3, 2, 7, 0, 11), RunJudgmentSystem.ModernCompetitive);
    Assert(Near(accuracy, 3.35 / 6), "X-Accuracy did not use ADOFAI's judgment weights.");

    // FailedFloor weighs 0.2 and also counts once more in the denominator.
    accuracy = RunJudgmentTally.XAccuracy(Hits(4, 15, 15), RunJudgmentSystem.ModernClassic);
    Assert(Near(accuracy, 1.4 / 5), "FailedFloor was not weighed the way ADOFAI weighs it.");

    Assert(
      RunJudgmentTally.XAccuracy(Hits(12, 9), RunJudgmentSystem.ModernClassic) == null,
      "A run without player hits has no X-Accuracy in game."
    );
    Assert(
      RunJudgmentTally.XAccuracy(Hits(3, 4), RunJudgmentSystem.Legacy) == null,
      "Legacy X-Accuracy should stay unknown instead of using modern weights."
    );
    Console.WriteLine("PASS hit contexts give ADOFAI's editor X-Accuracy");
  }

  private static void RebuildsFailedRunsSavedWithoutJudgments(string root)
  {
    ActivityDatabaseSuite.SetDatabasePath(Path.Combine(root, "failed-run-judgment-repair.sqlite"));
    using (SqliteConnection connection = Database.OpenConnection())
    {
      ActivitySchema.Ensure(connection);
      using SqliteCommand command = connection.CreateCommand();
      command.CommandText =
        @"INSERT INTO app_sessions(id,started_at_utc,ended_at_utc,recorder_utc_offset_minutes)
VALUES('app','2026-11-28T00:00:00Z',NULL,0);
INSERT INTO levels(id,identity_key,source_kind,adofai_path,first_seen_at_utc,last_seen_at_utc)
VALUES('level','local:test',0,'test.adofai','2026-11-28T00:00:00Z','2026-11-28T00:00:00Z');
INSERT INTO level_sessions(id,level_id,app_session_id,opened_at_utc,closed_at_utc)
VALUES('session','level','app','2026-11-28T00:00:00Z',NULL);";
      command.ExecuteNonQuery();
    }

    var kept = new JudgmentCounts { XPerfect = 1, TooLate = 1 };
    SaveRun("retried", 0, "failed", RunJudgmentSystem.ModernCompetitive, new JudgmentCounts(), 1f, 4, 4, 3, 2, 7, 11);
    SaveRun("classic", 1, "failed", RunJudgmentSystem.ModernClassic, new JudgmentCounts(), 1f, 3, 4, 5, 6);
    SaveRun("legacy", 2, "failed", RunJudgmentSystem.Legacy, new JudgmentCounts(), 1f, 3, 4, 9);
    SaveRun("editor-return", 3, "failed", RunJudgmentSystem.ModernCompetitive, kept, 0.6f, 4, 8);
    SaveRun("cleared", 4, "cleared", RunJudgmentSystem.ModernCompetitive, new JudgmentCounts(), 1f, 4);
    SaveRun("multipress-only", 5, "failed", RunJudgmentSystem.ModernCompetitive, new JudgmentCounts(), 1f, 9);

    int repaired = FailedRunJudgmentRepair.RepairAll();

    Assert(repaired == 3, "Expected the three failed runs with judgments to rebuild, got " + repaired + ".");
    RunRecord retried = RunRepository.Get("retried");
    Assert(
      retried.JudgmentCounts.XPerfect == 2
        && retried.JudgmentCounts.PerfectMinus == 1
        && retried.JudgmentCounts.EarlyPerfect == 1
        && retried.JudgmentCounts.Late == 1
        && retried.JudgmentCounts.Overload == 1
        && Near(retried.XAccuracy, 4.15 / 6),
      "A failed run saved without judgments was not rebuilt from its hit contexts."
    );
    RunRecord classic = RunRepository.Get("classic");
    Assert(
      classic.JudgmentCounts.Perfect == 3 && classic.JudgmentCounts.LatePerfect == 1 && classic.XAccuracy == 0.9375f,
      "A classic run was not rebuilt with classic Perfects."
    );
    RunRecord legacy = RunRepository.Get("legacy");
    Assert(
      legacy.JudgmentCounts.Perfect == 1
        && legacy.JudgmentCounts.LatePerfect == 1
        && legacy.JudgmentCounts.Overload == 1
        && legacy.XAccuracy == null,
      "A legacy run should get its counts and lose the wrong 100% X-Accuracy."
    );
    RunRecord editorReturn = RunRepository.Get("editor-return");
    Assert(
      editorReturn.JudgmentCounts.XPerfect == 1
        && editorReturn.JudgmentCounts.TooLate == 1
        && editorReturn.XAccuracy == 0.6f,
      "A failed run saved with its judgments was changed."
    );
    Assert(
      RunTally(RunRepository.Get("cleared")) == 0 && RunRepository.Get("cleared").XAccuracy == 1f,
      "Only failed runs are rebuilt."
    );
    Assert(RunTally(RunRepository.Get("multipress-only")) == 0, "A run whose hits count no judgment was changed.");
    Assert(FailedRunJudgmentRepair.RepairAll() == 0, "A second pass found more runs to rebuild.");
    Console.WriteLine("PASS failed runs saved without judgments are rebuilt from their hit contexts once");
  }

  private static void SaveRun(
    string id,
    int index,
    string result,
    RunJudgmentSystem judgmentSystem,
    JudgmentCounts counts,
    float xAccuracy,
    params int[] margins
  )
  {
    var payload = new RecordedRunPayload();
    for (int i = 0; i < margins.Length; i++)
      payload.HitContexts.Add(
        new RecordedHitContext
        {
          CurrentFloorID = i + 1,
          ResolvedHitMargin = margins[i],
          TimeUs = (i + 1) * 100_000L,
        }
      );
    RunRepository.Save(
      new RunRecord
      {
        Id = id,
        LevelSessionId = "session",
        RunIndex = index,
        StartedAtUtc = "2026-11-28T01:00:00Z",
        EndedAtUtc = "2026-11-28T01:01:00Z",
        StartTile = 0,
        LastTile = margins.Length,
        Result = result,
        XAccuracy = xAccuracy,
        JudgmentSystem = judgmentSystem,
        JudgmentCounts = counts,
        InputCount = 1,
        HitContextCount = margins.Length,
        ReplayArtifact = new ReplayArtifact
        {
          RunId = id,
          InputCount = 1,
          HitContextCount = margins.Length,
          InputCsv = Array.Empty<byte>(),
          HitContextCsv = payload.ToHitContextCsvBytes(),
          MetadataJson = "{}",
        },
      }
    );
  }

  private static int RunTally(RunRecord run)
  {
    JudgmentCounts c = run.JudgmentCounts;
    return c.Overload
      + c.TooEarly
      + c.Early
      + c.EarlyPerfect
      + c.Perfect
      + c.PerfectMinus
      + c.XPerfect
      + c.PerfectPlus
      + c.LatePerfect
      + c.Late
      + c.TooLate
      + c.Miss;
  }

  private static bool Near(float? actual, double expected) =>
    actual.HasValue && Math.Abs(actual.Value - expected) < 1e-6;

  private static ReplayHitContext[] Hits(params int[] margins)
  {
    var hits = new ReplayHitContext[margins.Length];
    for (int i = 0; i < margins.Length; i++)
      hits[i] = new ReplayHitContext(0, 0, 0, false, false, false, 0, 0, false, false, 0, margins[i], (i + 1) * 1_000L);
    return hits;
  }
}
