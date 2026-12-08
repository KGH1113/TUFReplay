using System.Reflection;
using System.Text;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json.Linq;
using TUFReplay.Activity.Charts;
using TUFReplay.Activity.Migrations;
using TUFReplay.Activity.Models;
using TUFReplay.Activity.Repositories;
using TUFReplay.Activity.Tracking;
using TUFReplay.ModApi.Models;
using TUFReplay.Recording.Input;
using TUFReplay.Replay.Models;
using TUFReplay.Shared.Database;
using static TestFixture;

// A run is saved the moment it is cleared or failed, then completed with what its clear or
// fail screen recorded. Leaving that screen any way at all must keep the run.
internal static class RunEndSaveSuite
{
  private static readonly string[] OneKey = { "100,32,1,-1,0" };
  private static readonly string[] KeyAndScreen = { "100,32,1,-1,0", "300,32,0,-1,0" };

  internal static void RunAll(string root)
  {
    PropertyInfo pathProperty = typeof(Database).GetProperty("DbPath", BindingFlags.Public | BindingFlags.Static);
    string previousPath = Database.DbPath;
    try
    {
      TestClearSavedAtItsEndThenCompleted(root, pathProperty);
      TestRunKeptWhenItsScreenIsNeverCompleted(root, pathProperty);
      TestFailedEndSaveIsSavedWhole(root, pathProperty);
      TestRunDeletedOnItsScreenStaysDeleted(root, pathProperty);
      TestScreenWithoutReplayKeepsTheEndReplay(root, pathProperty);
      Console.WriteLine("TUFReplay run end save tests passed.");
    }
    finally
    {
      pathProperty.SetValue(null, previousPath);
    }
  }

  private static void TestClearSavedAtItsEndThenCompleted(string root, PropertyInfo pathProperty)
  {
    RecordingActivityTracker tracker = OpenTracker(root, pathProperty, "clear");
    RecordedRunPayload ended = Payload(terminalTimeUs: 200, xAccuracy: 0.9f, 100);
    RunRecord draft = tracker.CreateRunDraft(ended, 0, 10);
    RunRecord row = EndRow(draft, ended, "cleared");
    row.RunStates = States(new[] { State("Test.Attempts", "{\"Attempt\":1}") }, new[] { Event("Test.Keys", 150) });

    RecordingActivityTracker.EndedRunWrite write = tracker.SaveEndedRun(row, ended, null);
    Assert(write.Saved.Wait(TimeSpan.FromSeconds(10)) && write.Saved.Result, "The clear was not saved as it ended.");
    Assert(RunRepository.IsLocked(draft.Id), "A clear saved as it ended was not locked.");
    Assert(InputLines(draft.Id).SequenceEqual(OneKey), "The run saved as it ended lost its keys.");
    Assert(TerminalTimeUs(draft.Id) == 200, "The run saved as it ended has no end on its timeline.");
    Assert(
      tracker.CreateRunDraft(ended, 0, 10).RunIndex == draft.RunIndex + 1,
      "The next attempt reused the index of the run saved as it ended."
    );

    // The clear screen adds a key release, a later end and a late mod state and event.
    RecordedRunPayload completed = Payload(terminalTimeUs: 500, xAccuracy: 0.5f, 100, 300);
    completed.EndedAtUtc = "2026-12-07T11:08:30.0000000Z";
    Complete(draft, completed, "cleared");
    draft.RunStates = States(
      new[] { State("Test.Attempts", "{\"Attempt\":1}"), State("Test.Late", "{\"Attempt\":2}") },
      new[] { Event("Test.Keys", 150), Event("Test.Keys", 400) }
    );
    Task<bool> finished = tracker.FinishRun(draft, completed, write, null, null);
    Assert(finished.Wait(TimeSpan.FromSeconds(10)) && finished.Result, "Completing the clear failed.");

    Assert(Count("runs") == 1, "Completing the clear saved a second run.");
    Assert(InputLines(draft.Id).SequenceEqual(KeyAndScreen), "The clear screen's keys were not added.");
    Assert(TerminalTimeUs(draft.Id) == 500, "The clear screen's end was not added.");
    Assert(
      Scalar("SELECT ended_at_utc FROM runs WHERE id=@id", draft.Id) as string == completed.EndedAtUtc,
      "The run does not end when its screen ended."
    );
    Assert(
      Math.Abs(Convert.ToDouble(Scalar("SELECT x_accuracy FROM runs WHERE id=@id", draft.Id)) - 0.9) < 1e-6,
      "Completing the run changed the X-Accuracy it had as it ended."
    );
    Assert(RunRepository.IsLocked(draft.Id), "Completing the clear unlocked it.");
    Assert(
      Convert.ToInt32(Scalar("SELECT count(*) FROM run_states WHERE run_id=@id", draft.Id)) == 2,
      "A mod state that arrived on the clear screen was not added."
    );
    Assert(
      Convert.ToInt32(Scalar("SELECT count(*) FROM run_events WHERE run_id=@id", draft.Id)) == 2
        && Convert.ToInt64(Scalar("SELECT max(seq) FROM run_events WHERE run_id=@id", draft.Id)) == 1,
      "Mod events were duplicated or lost when the clear screen was added."
    );
    Finish(tracker);
  }

  private static void TestRunKeptWhenItsScreenIsNeverCompleted(string root, PropertyInfo pathProperty)
  {
    RecordingActivityTracker tracker = OpenTracker(root, pathProperty, "screen-lost");
    RecordedRunPayload ended = Payload(terminalTimeUs: 200, xAccuracy: 0.9f, 100);
    RunRecord draft = tracker.CreateRunDraft(ended, 0, 10);
    RecordingActivityTracker.EndedRunWrite write = tracker.SaveEndedRun(EndRow(draft, ended, "cleared"), ended, null);
    Assert(write.Saved.Wait(TimeSpan.FromSeconds(10)) && write.Saved.Result, "The clear was not saved as it ended.");
    // The game closes, crashes or a mod leaves the screen in a way nothing completes.
    tracker.StopAppSession();
    Finish(tracker);
    Assert(
      RunRepository.Exists(draft.Id) && RunRepository.IsLocked(draft.Id),
      "A clear whose screen never ended was lost."
    );
    Assert(Count("app_sessions") == 1, "The session of a clear saved as it ended was deleted as empty.");
  }

  private static void TestFailedEndSaveIsSavedWhole(string root, PropertyInfo pathProperty)
  {
    RecordingActivityTracker tracker = OpenTracker(root, pathProperty, "end-save-fails");
    // An unknown replay reason breaks the row's check, so the end save fails.
    RecordedRunPayload ended = Payload(terminalTimeUs: 200, xAccuracy: 0.9f, 100);
    ended.InputFailureReason = "not-a-reason";
    RunRecord draft = tracker.CreateRunDraft(ended, 0, 10);
    RecordingActivityTracker.EndedRunWrite write = tracker.SaveEndedRun(EndRow(draft, ended, "failed"), ended, null);
    Assert(write.Saved.Wait(TimeSpan.FromSeconds(10)) && !write.Saved.Result, "The broken end save was written.");
    Assert(!RunRepository.Exists(draft.Id), "The broken end save left a row behind.");

    RecordedRunPayload completed = Payload(terminalTimeUs: 500, xAccuracy: 0.9f, 100, 300);
    Complete(draft, completed, "failed");
    bool failed = false;
    bool persisted = false;
    Task<bool> finished = tracker.FinishRun(draft, completed, write, () => persisted = true, _ => failed = true);
    Assert(
      finished.Wait(TimeSpan.FromSeconds(10)) && finished.Result,
      "The run was not saved whole after its end save failed."
    );
    Finish(tracker);
    Assert(persisted && !failed, "The whole save did not report the run as saved.");
    Assert(InputLines(draft.Id).SequenceEqual(KeyAndScreen), "The whole save lost keys.");
    Assert(!RunRepository.IsLocked(draft.Id), "A failed run was saved locked.");
    Finish(tracker);
  }

  private static void TestRunDeletedOnItsScreenStaysDeleted(string root, PropertyInfo pathProperty)
  {
    RecordingActivityTracker tracker = OpenTracker(root, pathProperty, "deleted");
    RecordedRunPayload ended = Payload(terminalTimeUs: 200, xAccuracy: 0.9f, 100);
    RunRecord draft = tracker.CreateRunDraft(ended, 0, 10);
    RecordingActivityTracker.EndedRunWrite write = tracker.SaveEndedRun(EndRow(draft, ended, "failed"), ended, null);
    Assert(
      write.Saved.Wait(TimeSpan.FromSeconds(10)) && write.Saved.Result,
      "The failed run was not saved as it ended."
    );
    Execute("DELETE FROM runs WHERE id=@id", draft.Id);

    RecordedRunPayload completed = Payload(terminalTimeUs: 500, xAccuracy: 0.9f, 100, 300);
    Complete(draft, completed, "failed");
    bool persisted = false;
    Task<bool> finished = tracker.FinishRun(draft, completed, write, () => persisted = true, null);
    Assert(finished.Wait(TimeSpan.FromSeconds(10)) && !finished.Result, "A deleted run was reported as saved.");
    Finish(tracker);
    Assert(!persisted && !RunRepository.Exists(draft.Id), "Completing a deleted run brought it back.");
    Finish(tracker);
  }

  private static void TestScreenWithoutReplayKeepsTheEndReplay(string root, PropertyInfo pathProperty)
  {
    RecordingActivityTracker tracker = OpenTracker(root, pathProperty, "screen-without-replay");
    RecordedRunPayload ended = Payload(terminalTimeUs: 200, xAccuracy: 0.9f, 100);
    RunRecord draft = tracker.CreateRunDraft(ended, 0, 10);
    RecordingActivityTracker.EndedRunWrite write = tracker.SaveEndedRun(EndRow(draft, ended, "failed"), ended, null);
    Assert(
      write.Saved.Wait(TimeSpan.FromSeconds(10)) && write.Saved.Result,
      "The failed run was not saved as it ended."
    );

    // Key capture broke on the fail screen, after the attempt was over.
    RecordedRunPayload completed = Payload(terminalTimeUs: 500, xAccuracy: 0.9f, 100, 300);
    completed.InputReadFailures = 1;
    Complete(draft, completed, "failed");
    Task<bool> finished = tracker.FinishRun(draft, completed, write, null, null);
    Assert(finished.Wait(TimeSpan.FromSeconds(10)) && finished.Result, "Completing the failed run failed.");
    Assert(
      InputLines(draft.Id).SequenceEqual(OneKey)
        && Scalar("SELECT replay_unavailable_reason FROM runs WHERE id=@id", draft.Id) is DBNull,
      "A broken fail screen replaced the attempt's replay."
    );
    Finish(tracker);
  }

  private static RecordingActivityTracker OpenTracker(string root, PropertyInfo pathProperty, string name)
  {
    pathProperty.SetValue(null, Path.Combine(root, "run-end-save-" + name + ".sqlite"));
    using (SqliteConnection setup = Database.OpenConnection())
      ActivitySchema.Ensure(setup);
    string chart = Path.Combine(root, "run-end-save-" + name + ".adofai");
    File.WriteAllText(chart, "{\"settings\":{\"song\":\"Song\",\"artist\":\"Artist\",\"author\":\"Author\"}}");
    var tracker = new RecordingActivityTracker();
    Assert(
      tracker.OpenLevel(chart, null, 10, new GameplayChartHashes(new byte[32], new byte[32])),
      "Level draft failed."
    );
    return tracker;
  }

  // The run's end on its timeline, then its key times: a press, a release, and so on.
  private static RecordedRunPayload Payload(long terminalTimeUs, float xAccuracy, params long[] keyTimes)
  {
    var payload = new RecordedRunPayload
    {
      StartedAtUtc = "2026-12-07T11:01:35.0000000Z",
      EndedAtUtc = "2026-12-07T11:07:50.0000000Z",
      TerminalTimeUs = terminalTimeUs,
      XAccuracy = xAccuracy,
      GameplayHash = new byte[32],
      GameplayHashVersion = GameplayChartHash.Version,
      GameplayHashV5 = new byte[32],
    };
    for (int index = 0; index < keyTimes.Length; index++)
      payload.Inputs.Add(
        new RecordedInput(keyTimes[index], 32, index % 2 == 0 ? RecordInputFlags.Down : default(RecordInputFlags))
      );
    return payload;
  }

  private static RunRecord EndRow(RunRecord draft, RecordedRunPayload ended, string result)
  {
    RunRecord row = draft.Copy();
    row.EndedAtUtc = ended.EndedAtUtc;
    row.LastTile = 10;
    row.Result = result;
    row.InputCount = ended.Inputs.Count;
    return row;
  }

  private static void Complete(RunRecord draft, RecordedRunPayload completed, string result)
  {
    draft.EndedAtUtc = completed.EndedAtUtc;
    draft.LastTile = 10;
    draft.Result = result;
    draft.InputCount = completed.Inputs.Count;
  }

  private static CapturedRunStates States(RunStateRecord[] states, RunEventRecord[] events) =>
    new CapturedRunStates(states, events);

  private static RunStateRecord State(string id, string json) =>
    new RunStateRecord
    {
      StateId = id,
      ShapeId = "shape-" + id,
      ShapeJson = "{\"kind\":\"object\"}",
      ValueJson = json,
      SavedAtUtc = "2026-12-07T11:01:36.0000000Z",
    };

  private static RunEventRecord Event(string id, long timeUs) =>
    new RunEventRecord
    {
      StateId = id,
      EventType = "Test.KeyEvent",
      ShapeId = "shape-" + id,
      ShapeJson = "{\"kind\":\"object\"}",
      ValueJson = "{}",
      TimeUs = timeUs,
    };

  private static string[] InputLines(string runId)
  {
    StoredReplayRun stored = RunRepository.GetReplayRun(runId);
    Assert(stored != null, "The run has no replay.");
    return Encoding.UTF8.GetString(stored.InputCsv).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
  }

  private static long TerminalTimeUs(string runId)
  {
    string metadata = (string)Scalar("SELECT metadata_json FROM replay_artifacts WHERE run_id=@id", runId);
    return JObject.Parse(metadata).Value<long>("terminalTimeUs");
  }

  private static int Count(string table) => Convert.ToInt32(Scalar("SELECT count(*) FROM " + table, null));

  private static object Scalar(string sql, string runId)
  {
    using SqliteConnection connection = Database.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = sql;
    if (runId != null)
      command.Parameters.AddWithValue("@id", runId);
    return command.ExecuteScalar();
  }

  private static void Execute(string sql, string runId)
  {
    using SqliteConnection connection = Database.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = sql;
    command.Parameters.AddWithValue("@id", runId);
    command.ExecuteNonQuery();
  }

  private static void Finish(RecordingActivityTracker tracker) =>
    Assert(tracker.PendingWrites.Wait(TimeSpan.FromSeconds(10)), "The activity writer did not finish.");
}
