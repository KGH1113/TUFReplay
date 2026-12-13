using System.Reflection;
using Microsoft.Data.Sqlite;
using TUFReplay.Activity.Migrations;
using TUFReplay.Activity.Models;
using TUFReplay.Activity.Repositories;
using TUFReplay.Recording.Sessions;
using TUFReplay.Replay.Models;
using TUFReplay.Shared.Database;
using static TestFixture;

// A run whose replay is unavailable is still saved, whatever the reason. The runs table's CHECK
// used to allow only the reasons version 1 shipped with, so runs marked with an input_* reason
// were not saved at all.
internal static class RunUnavailableReasonSuite
{
  internal static void RunAll(string root)
  {
    TestReasonListIsComplete();
    TestEveryReasonSaves(root);
    TestRunWithInputFaultSaves(root);
    TestOldCheckIsWidenedInPlace(root);
  }

  private static void TestReasonListIsComplete()
  {
    var constants = new HashSet<string>(
      typeof(ReplayUnavailableReasons)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.IsLiteral && field.FieldType == typeof(string))
        .Select(field => (string)field.GetRawConstantValue())
    );
    Assert(
      constants.SetEquals(ReplayUnavailableReasons.All) && constants.Count == ReplayUnavailableReasons.All.Count,
      "ReplayUnavailableReasons.All does not list every reason."
    );
    Console.WriteLine("PASS every replay-unavailable reason is listed");
  }

  private static void TestEveryReasonSaves(string root)
  {
    Open(root, "every-reason.sqlite");
    int index = 0;
    foreach (string reason in ReplayUnavailableReasons.All)
    {
      RunRecord run = NewRun("run-" + reason, index++);
      run.ReplayUnavailableReason = reason;
      RunRepository.Save(run);
      Assert(RunRepository.Get(run.Id).ReplayUnavailableReason == reason, "The run lost its reason: " + reason);
    }
    Console.WriteLine("PASS runs save with every replay-unavailable reason");
  }

  // The path a recorded run takes: a capture fault keeps the replay out and marks why.
  private static void TestRunWithInputFaultSaves(string root)
  {
    Open(root, "input-fault.sqlite");
    var payload = new RecordedRunPayload { InputFailureReason = ReplayUnavailableReasons.InputEventDelayed };
    RunRecord run = RecordingPayloadBuilder.Apply(NewRun("late-input", 0), payload);
    RunRepository.Save(run);
    RunRecord saved = RunRepository.Get("late-input");
    Assert(
      saved != null
        && saved.ReplayUnavailableReason == ReplayUnavailableReasons.InputEventDelayed
        && !saved.ReplayPlayable,
      "A run with late input was not saved without its replay."
    );
    Console.WriteLine("PASS a run with an input capture fault is saved without its replay");
  }

  // A file from 1.3.3 and earlier: the old CHECK, and the lock column added at the end in place.
  private static void TestOldCheckIsWidenedInPlace(string root)
  {
    Open(root, "old-check.sqlite");
    using SqliteConnection connection = Database.OpenConnection();
    Exec(connection, "PRAGMA foreign_keys=OFF;");
    Exec(
      connection,
      @"DROP TABLE runs;
CREATE TABLE runs (
  id TEXT PRIMARY KEY,
  level_session_id TEXT NOT NULL REFERENCES level_sessions(id),
  run_index INTEGER NOT NULL,
  started_at_utc TEXT NOT NULL,
  ended_at_utc TEXT,
  start_tile INTEGER NOT NULL DEFAULT 0,
  last_tile INTEGER,
  result TEXT NOT NULL DEFAULT 'unknown',
  no_fail_mode INTEGER NOT NULL DEFAULT 0,
  gameplay_start_song_position REAL,
  level_pitch_percent INTEGER,
  effective_pitch REAL,
  x_accuracy REAL,
  judgment_difficulty INTEGER,
  judgment_system INTEGER NOT NULL DEFAULT 0 CHECK(judgment_system IN (0,1,2)),
  judgment_overload INTEGER NOT NULL DEFAULT 0,
  judgment_too_early INTEGER NOT NULL DEFAULT 0,
  judgment_early INTEGER NOT NULL DEFAULT 0,
  judgment_early_perfect INTEGER NOT NULL DEFAULT 0,
  judgment_perfect INTEGER NOT NULL DEFAULT 0,
  judgment_perfect_minus INTEGER NOT NULL DEFAULT 0,
  judgment_x_perfect INTEGER NOT NULL DEFAULT 0,
  judgment_perfect_plus INTEGER NOT NULL DEFAULT 0,
  judgment_late_perfect INTEGER NOT NULL DEFAULT 0,
  judgment_late INTEGER NOT NULL DEFAULT 0,
  judgment_too_late INTEGER NOT NULL DEFAULT 0,
  judgment_miss INTEGER NOT NULL DEFAULT 0,
  input_count INTEGER NOT NULL DEFAULT 0,
  hit_context_count INTEGER NOT NULL DEFAULT 0,
  replay_unavailable_reason TEXT,
  UNIQUE(level_session_id, run_index),
  CHECK(replay_unavailable_reason IS NULL OR replay_unavailable_reason IN (
    'legacy_engine','capture_incomplete','unsupported_engine','unsupported_format','payload_missing'
  ))
);
ALTER TABLE runs ADD COLUMN locked INTEGER NOT NULL DEFAULT 0;
CREATE INDEX idx_runs_level_index ON runs(level_session_id,run_index);
CREATE INDEX idx_runs_start_tile ON runs(level_session_id,start_tile,run_index);
INSERT INTO runs(id,level_session_id,run_index,started_at_utc,result,x_accuracy,judgment_perfect,input_count,locked)
VALUES('kept','level-session',0,'2026-12-13T00:00:00Z','cleared',99.5,321,640,1);
INSERT INTO replay_artifacts(run_id,engine_id,format_version,input_count,hit_context_count,input_csv,hit_context_csv,metadata_json)
VALUES('kept','engine',1,640,320,x'01',x'02','{}');
INSERT INTO run_state_shapes(shape_id,shape_json,first_seen_at_utc) VALUES('shape','{}','2026-12-13T00:00:00Z');
INSERT INTO run_states(run_id,state_id,shape_id,value_json,saved_at_utc)
VALUES('kept','mod','shape','{}','2026-12-13T00:00:00Z');
INSERT INTO run_events(run_id,state_id,seq,time_us,event_type,shape_id,value_json)
VALUES('kept','mod',0,1000,'hit','shape','{}');"
    );
    Exec(connection, "PRAGMA foreign_keys=ON;");
    try
    {
      RunRepository.Save(WithReason(NewRun("rejected", 1), ReplayUnavailableReasons.InputEventDelayed));
      Assert(false, "The old CHECK took a newer reason.");
    }
    catch (SqliteException) { }

    ActivitySchema.Ensure(connection);
    string tableSql = Scalar<string>(connection, "SELECT sql FROM sqlite_master WHERE type='table' AND name='runs'");
    Assert(
      ReplayUnavailableReasons.All.All(reason => tableSql.Contains("'" + reason + "'")),
      "The runs table still refuses some reasons."
    );
    Assert(
      Scalar<string>(
        connection,
        "SELECT result || ',' || x_accuracy || ',' || judgment_perfect || ',' || input_count || ',' || locked FROM runs WHERE id='kept'"
      ) == "cleared,99.5,321,640,1",
      "The rebuild changed a saved run."
    );
    Assert(
      Scalar<long>(connection, "SELECT count(*) FROM replay_artifacts WHERE run_id='kept'") == 1
        && Scalar<long>(connection, "SELECT count(*) FROM run_states WHERE run_id='kept'") == 1
        && Scalar<long>(connection, "SELECT count(*) FROM run_events WHERE run_id='kept'") == 1,
      "The rebuild dropped a run's replay or mod states."
    );
    Assert(
      Scalar<long>(
        connection,
        "SELECT count(*) FROM sqlite_master WHERE type='index' AND name IN ('idx_runs_level_index','idx_runs_start_tile')"
      ) == 2,
      "The rebuild lost the runs indexes."
    );
    Assert(Scalar<long>(connection, "PRAGMA foreign_keys;") == 1, "Foreign keys stayed off after the rebuild.");
    Assert(
      Scalar<long>(connection, "PRAGMA user_version;") == ActivitySchema.Version,
      "The rebuild changed the version."
    );

    RunRepository.Save(WithReason(NewRun("late-input", 1), ReplayUnavailableReasons.InputEventDelayed));
    Assert(
      RunRepository.Get("late-input").ReplayUnavailableReason == ReplayUnavailableReasons.InputEventDelayed,
      "A run with late input still failed to save after the rebuild."
    );

    ActivitySchema.Ensure(connection);
    Assert(
      Scalar<string>(connection, "SELECT sql FROM sqlite_master WHERE type='table' AND name='runs'") == tableSql,
      "A widened table was rebuilt again."
    );

    // Deleting a run still takes its replay and mod states with it.
    Exec(connection, "DELETE FROM runs WHERE id='kept';");
    Assert(
      Scalar<long>(connection, "SELECT count(*) FROM replay_artifacts WHERE run_id='kept'") == 0
        && Scalar<long>(connection, "SELECT count(*) FROM run_states WHERE run_id='kept'") == 0
        && Scalar<long>(connection, "SELECT count(*) FROM run_events WHERE run_id='kept'") == 0,
      "Run deletes no longer cascade after the rebuild."
    );
    Console.WriteLine("PASS an old runs table takes every reason after an in-place rebuild");
  }

  private static void Open(string root, string name)
  {
    ActivityDatabaseSuite.SetDatabasePath(Path.Combine(root, name));
    using SqliteConnection connection = Database.OpenConnection();
    ActivitySchema.Ensure(connection);
    Exec(
      connection,
      @"INSERT INTO app_sessions(id,started_at_utc,recorder_utc_offset_minutes) VALUES('app','2026-12-13T00:00:00Z',0);
INSERT INTO levels(id,identity_key,source_kind,adofai_path,first_seen_at_utc,last_seen_at_utc)
VALUES('level','local:test',0,'test.adofai','2026-12-13T00:00:00Z','2026-12-13T00:00:00Z');
INSERT INTO level_sessions(id,level_id,app_session_id,opened_at_utc)
VALUES('level-session','level','app','2026-12-13T00:00:00Z');"
    );
  }

  private static RunRecord NewRun(string id, int index) =>
    new RunRecord
    {
      Id = id,
      LevelSessionId = "level-session",
      RunIndex = index,
      StartedAtUtc = "2026-12-13T00:00:00Z",
      EndedAtUtc = "2026-12-13T00:01:00Z",
      StartTile = 0,
      LastTile = 40,
      Result = "failed",
      JudgmentCounts = new JudgmentCounts(),
    };

  private static RunRecord WithReason(RunRecord run, string reason)
  {
    run.ReplayUnavailableReason = reason;
    return run;
  }

  private static void Exec(SqliteConnection connection, string sql)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = sql;
    command.ExecuteNonQuery();
  }

  private static T Scalar<T>(SqliteConnection connection, string sql)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = sql;
    return (T)Convert.ChangeType(command.ExecuteScalar(), typeof(T));
  }
}
