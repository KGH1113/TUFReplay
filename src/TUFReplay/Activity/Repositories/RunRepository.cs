using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using TUFReplay.Activity.Charts;
using TUFReplay.Activity.Models;
using TUFReplay.Composition;
using TUFReplay.Microphone.Repositories;
using TUFReplay.ModApi.Repositories;
using TUFReplay.Replay.Export;
using TUFReplay.Replay.Models;
using TUFReplay.Shared.Database;
using TUFReplay.YouTube.Repositories;
using DatabaseStore = TUFReplay.Shared.Database.Database;

namespace TUFReplay.Activity.Repositories;

public static class RunRepository
{
  public static void Save(RunRecord r)
  {
    JudgmentCounts judgments = r.JudgmentCounts ?? new JudgmentCounts();
    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteTransaction transaction = c.BeginTransaction();
    using SqliteCommand q = c.CreateCommand();
    q.Transaction = transaction;
    q.CommandText =
      @"INSERT INTO runs(
id,level_session_id,run_index,started_at_utc,ended_at_utc,start_tile,last_tile,result,no_fail_mode,
gameplay_start_song_position,level_pitch_percent,effective_pitch,x_accuracy,judgment_difficulty,judgment_system,
judgment_overload,judgment_too_early,judgment_early,judgment_early_perfect,judgment_perfect,
judgment_perfect_minus,judgment_x_perfect,judgment_perfect_plus,
judgment_late_perfect,judgment_late,judgment_too_late,judgment_miss,
input_count,hit_context_count,replay_unavailable_reason,locked
) VALUES(
@id,@level,@idx,@start,@end,@startTile,@last,@result,@nf,
@song,@pitch,@effective,@xAccuracy,@judgmentDifficulty,@judgmentSystem,
@judgmentOverload,@judgmentTooEarly,@judgmentEarly,@judgmentEarlyPerfect,@judgmentPerfect,
@judgmentPerfectMinus,@judgmentXPerfect,@judgmentPerfectPlus,
@judgmentLatePerfect,@judgmentLate,@judgmentTooLate,@judgmentMiss,
@inputs,@hits,@replayUnavailableReason,@locked
)";
    q.Parameters.AddWithValue("@id", r.Id);
    q.Parameters.AddWithValue("@level", r.LevelSessionId);
    q.Parameters.AddWithValue("@idx", r.RunIndex);
    q.Parameters.AddWithValue("@start", r.StartedAtUtc);
    q.Parameters.AddWithValue("@end", DbValue.From(r.EndedAtUtc));
    q.Parameters.AddWithValue("@startTile", r.StartTile);
    q.Parameters.AddWithValue("@last", DbValue.From(r.LastTile));
    q.Parameters.AddWithValue("@result", r.Result ?? "unknown");
    q.Parameters.AddWithValue("@nf", DbValue.Bool(r.NoFailMode));
    q.Parameters.AddWithValue("@song", DbValue.From(r.GameplayStartSongPosition));
    q.Parameters.AddWithValue("@pitch", DbValue.From(r.LevelPitchPercent));
    q.Parameters.AddWithValue("@effective", DbValue.From(r.EffectivePitch));
    q.Parameters.AddWithValue("@xAccuracy", DbValue.From(r.XAccuracy));
    q.Parameters.AddWithValue(
      "@judgmentDifficulty",
      DbValue.From(r.JudgmentDifficulty.HasValue ? (int?)r.JudgmentDifficulty.Value : null)
    );
    q.Parameters.AddWithValue("@judgmentSystem", (int)r.JudgmentSystem);
    q.Parameters.AddWithValue("@judgmentOverload", judgments.Overload);
    q.Parameters.AddWithValue("@judgmentTooEarly", judgments.TooEarly);
    q.Parameters.AddWithValue("@judgmentEarly", judgments.Early);
    q.Parameters.AddWithValue("@judgmentEarlyPerfect", judgments.EarlyPerfect);
    q.Parameters.AddWithValue("@judgmentPerfect", judgments.Perfect);
    q.Parameters.AddWithValue("@judgmentPerfectMinus", judgments.PerfectMinus);
    q.Parameters.AddWithValue("@judgmentXPerfect", judgments.XPerfect);
    q.Parameters.AddWithValue("@judgmentPerfectPlus", judgments.PerfectPlus);
    q.Parameters.AddWithValue("@judgmentLatePerfect", judgments.LatePerfect);
    q.Parameters.AddWithValue("@judgmentLate", judgments.Late);
    q.Parameters.AddWithValue("@judgmentTooLate", judgments.TooLate);
    q.Parameters.AddWithValue("@judgmentMiss", judgments.Miss);
    q.Parameters.AddWithValue("@inputs", r.InputCount);
    q.Parameters.AddWithValue("@hits", r.HitContextCount);
    q.Parameters.AddWithValue("@replayUnavailableReason", DbValue.From(r.ReplayUnavailableReason));
    q.Parameters.AddWithValue("@locked", DbValue.Bool(r.Locked));
    q.ExecuteNonQuery();

    if (r.ReplayArtifact != null)
      WriteArtifact(q, r.Id, r.ReplayArtifact, replace: false);
    RunStateRepository.Insert(c, transaction, r.Id, r.RunStates);
    transaction.Commit();
  }

  /// <summary>
  /// Adds what a run recorded after it ended, on its clear or fail screen, to the row saved when it
  /// ended: its keys, end time, replay metadata and the mods' states and events. The result, tiles,
  /// judgments and lock stay as saved then. Without a playable replay the one saved at the end is
  /// kept. False when the row is gone, as when the player deleted it meanwhile.
  /// </summary>
  public static bool MergeEndedRun(RunRecord r)
  {
    ReplayArtifact artifact = r.ReplayArtifact;
    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteTransaction transaction = c.BeginTransaction();
    using SqliteCommand q = c.CreateCommand();
    q.Transaction = transaction;
    q.CommandText =
      artifact != null
        ? "UPDATE runs SET ended_at_utc=@end,input_count=@inputs,hit_context_count=@hits,replay_unavailable_reason=NULL WHERE id=@id"
        : "UPDATE runs SET ended_at_utc=@end WHERE id=@id";
    q.Parameters.AddWithValue("@id", r.Id);
    q.Parameters.AddWithValue("@end", DbValue.From(r.EndedAtUtc));
    if (artifact != null)
    {
      q.Parameters.AddWithValue("@inputs", r.InputCount);
      q.Parameters.AddWithValue("@hits", r.HitContextCount);
    }
    if (q.ExecuteNonQuery() == 0)
      return false;

    if (artifact != null)
      WriteArtifact(q, r.Id, artifact, replace: true);
    // States and events are written again whole; the ones saved at the end keep their keys.
    RunStateRepository.Insert(c, transaction, r.Id, r.RunStates);
    transaction.Commit();
    return true;
  }

  private static void WriteArtifact(SqliteCommand q, string runId, ReplayArtifact artifact, bool replace)
  {
    q.Parameters.Clear();
    q.CommandText =
      (replace ? "INSERT OR REPLACE" : "INSERT")
      + @" INTO replay_artifacts(
run_id,engine_id,format_version,input_count,hit_context_count,input_csv,hit_context_csv,metadata_json
) VALUES(@run,@engine,@format,@inputs,@hits,@inputCsv,@hitCsv,@metadata)";
    q.Parameters.AddWithValue("@run", runId);
    q.Parameters.AddWithValue("@engine", artifact.EngineId);
    q.Parameters.AddWithValue("@format", artifact.FormatVersion);
    q.Parameters.AddWithValue("@inputs", artifact.InputCount);
    q.Parameters.AddWithValue("@hits", artifact.HitContextCount);
    q.Parameters.AddWithValue("@inputCsv", ReplayArtifactStorage.Encode(artifact.InputCsv));
    q.Parameters.AddWithValue("@hitCsv", ReplayArtifactStorage.Encode(artifact.HitContextCsv));
    q.Parameters.AddWithValue("@metadata", artifact.MetadataJson ?? "{}");
    q.ExecuteNonQuery();
  }

  public static int GetNextRunIndex(string id)
  {
    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteCommand q = c.CreateCommand();
    q.CommandText = "SELECT coalesce(max(run_index),-1)+1 FROM runs WHERE level_session_id=@id";
    q.Parameters.AddWithValue("@id", id);
    return System.Convert.ToInt32(q.ExecuteScalar());
  }

  public static bool Exists(string runId)
  {
    if (string.IsNullOrWhiteSpace(runId))
      return false;

    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteCommand q = c.CreateCommand();
    q.CommandText = "SELECT 1 FROM runs WHERE id=@id LIMIT 1";
    q.Parameters.AddWithValue("@id", runId);
    return q.ExecuteScalar() != null;
  }

  public static bool HasLegacyReplay()
  {
    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteCommand q = c.CreateCommand();
    q.CommandText =
      "SELECT 1 FROM runs WHERE replay_unavailable_reason=@reason AND (input_count > 0 OR hit_context_count > 0) LIMIT 1";
    q.Parameters.AddWithValue("@reason", ReplayUnavailableReasons.LegacyEngine);
    return q.ExecuteScalar() != null;
  }

  public static RunRecord Get(string runId)
  {
    if (string.IsNullOrWhiteSpace(runId))
      return null;

    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteCommand q = c.CreateCommand();
    q.CommandText = Select + " WHERE r.id=@id LIMIT 1";
    q.Parameters.AddWithValue("@id", runId);
    using SqliteDataReader r = q.ExecuteReader();
    if (!r.Read())
      return null;
    RunRecord result = Read(r);
    PopulateMetadata(new[] { result });
    return result;
  }

  // Returns false when the run is missing or locked; callers check IsLocked to tell them apart.
  public static bool Delete(string runId)
  {
    if (string.IsNullOrWhiteSpace(runId))
      return false;

    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteTransaction transaction = c.BeginTransaction();
    using SqliteCommand q = c.CreateCommand();
    q.Transaction = transaction;
    q.CommandText =
      @"SELECT r.level_session_id,l.level_id,l.app_session_id
FROM runs r
JOIN level_sessions l ON l.id=r.level_session_id
WHERE r.id=@id AND r.locked=0
LIMIT 1";
    q.Parameters.AddWithValue("@id", runId);

    string levelSessionId;
    string levelId;
    string appSessionId;
    using (SqliteDataReader reader = q.ExecuteReader())
    {
      if (!reader.Read())
        return false;
      levelSessionId = reader.GetString(0);
      levelId = reader.GetString(1);
      appSessionId = reader.GetString(2);
    }

    q.CommandText = "DELETE FROM runs WHERE id=@id AND locked=0";
    if (q.ExecuteNonQuery() == 0)
      return false;

    DeleteEmptyClosedParents(c, transaction, levelSessionId, levelId, appSessionId);
    transaction.Commit();
    return true;
  }

  public static bool IsLocked(string runId)
  {
    if (string.IsNullOrWhiteSpace(runId))
      return false;

    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteCommand q = c.CreateCommand();
    q.CommandText = "SELECT 1 FROM runs WHERE id=@id AND locked!=0 LIMIT 1";
    q.Parameters.AddWithValue("@id", runId);
    return q.ExecuteScalar() != null;
  }

  // Returns false when the run does not exist.
  public static bool SetLocked(string runId, bool locked)
  {
    if (string.IsNullOrWhiteSpace(runId))
      return false;

    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteCommand q = c.CreateCommand();
    q.CommandText = "UPDATE runs SET locked=@locked WHERE id=@id";
    q.Parameters.AddWithValue("@locked", DbValue.Bool(locked));
    q.Parameters.AddWithValue("@id", runId);
    return DatabaseStore.ExecuteNonQueryWithLockRetry(q) != 0;
  }

  // Locks the unlocked clears recorded in the app sessions and returns their ids.
  public static List<string> LockClearsInAppSessions(IReadOnlyList<string> appSessionIds)
  {
    var locked = new List<string>();
    if (appSessionIds == null || appSessionIds.Count == 0)
      return locked;

    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteTransaction transaction = c.BeginTransaction();
    ReadIdsInAppSessions(
      c,
      transaction,
      appSessionIds,
      "r.locked=0 AND " + ActivityRepository.ClearRunCondition,
      locked
    );
    ForEachBatch(
      locked,
      (start, count) =>
      {
        using SqliteCommand q = c.CreateCommand();
        q.Transaction = transaction;
        q.CommandText = "UPDATE runs SET locked=1 WHERE id IN (" + AddParameters(q, "@run", locked, start, count) + ")";
        q.ExecuteNonQuery();
      }
    );
    transaction.Commit();
    return locked;
  }

  public static List<string> ListUnlockedRunIdsInAppSessions(IReadOnlyList<string> appSessionIds)
  {
    var ids = new List<string>();
    if (appSessionIds == null || appSessionIds.Count == 0)
      return ids;
    using SqliteConnection c = DatabaseStore.OpenConnection();
    ReadIdsInAppSessions(c, null, appSessionIds, "r.locked=0", ids);
    return ids;
  }

  public static int CountLockedRunsInAppSessions(IReadOnlyList<string> appSessionIds)
  {
    var ids = new List<string>();
    if (appSessionIds == null || appSessionIds.Count == 0)
      return 0;
    using SqliteConnection c = DatabaseStore.OpenConnection();
    ReadIdsInAppSessions(c, null, appSessionIds, "r.locked!=0", ids);
    return ids.Count;
  }

  // Deletes, in one transaction, the given runs that are still unlocked and returns their ids.
  public static List<string> DeleteUnlocked(IReadOnlyList<string> runIds)
  {
    var deleted = new List<string>();
    if (runIds == null || runIds.Count == 0)
      return deleted;

    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteTransaction transaction = c.BeginTransaction();
    var parents = new Dictionary<string, KeyValuePair<string, string>>(System.StringComparer.Ordinal);
    ForEachBatch(
      runIds,
      (start, count) =>
      {
        using SqliteCommand q = c.CreateCommand();
        q.Transaction = transaction;
        q.CommandText =
          @"SELECT r.id,r.level_session_id,l.level_id,l.app_session_id
FROM runs r
JOIN level_sessions l ON l.id=r.level_session_id
WHERE r.locked=0 AND r.id IN ("
          + AddParameters(q, "@run", runIds, start, count)
          + ")";
        using SqliteDataReader reader = q.ExecuteReader();
        while (reader.Read())
        {
          deleted.Add(reader.GetString(0));
          parents[reader.GetString(1)] = new KeyValuePair<string, string>(reader.GetString(2), reader.GetString(3));
        }
      }
    );
    ForEachBatch(
      deleted,
      (start, count) =>
      {
        using SqliteCommand q = c.CreateCommand();
        q.Transaction = transaction;
        q.CommandText = "DELETE FROM runs WHERE id IN (" + AddParameters(q, "@run", deleted, start, count) + ")";
        q.ExecuteNonQuery();
      }
    );
    foreach (KeyValuePair<string, KeyValuePair<string, string>> parent in parents)
      DeleteEmptyClosedParents(c, transaction, parent.Key, parent.Value.Key, parent.Value.Value);
    transaction.Commit();
    return deleted;
  }

  // Open sessions stay even when empty: the recorder keeps writing runs into them.
  private static void DeleteEmptyClosedParents(
    SqliteConnection c,
    SqliteTransaction transaction,
    string levelSessionId,
    string levelId,
    string appSessionId
  )
  {
    using SqliteCommand q = c.CreateCommand();
    q.Transaction = transaction;
    q.CommandText =
      @"DELETE FROM level_sessions
WHERE id=@level
  AND closed_at_utc IS NOT NULL
  AND NOT EXISTS(SELECT 1 FROM runs WHERE level_session_id=@level)";
    q.Parameters.AddWithValue("@level", levelSessionId);
    if (q.ExecuteNonQuery() == 0)
      return;

    LevelRepository.DeleteIfOrphaned(c, transaction, levelId);
    q.Parameters.Clear();
    q.CommandText =
      @"DELETE FROM app_sessions
WHERE id=@app
  AND ended_at_utc IS NOT NULL
  AND NOT EXISTS(SELECT 1 FROM level_sessions WHERE app_session_id=@app)";
    q.Parameters.AddWithValue("@app", appSessionId);
    q.ExecuteNonQuery();
  }

  private static void ReadIdsInAppSessions(
    SqliteConnection c,
    SqliteTransaction transaction,
    IReadOnlyList<string> appSessionIds,
    string condition,
    List<string> output
  )
  {
    ForEachBatch(
      appSessionIds,
      (start, count) =>
      {
        using SqliteCommand q = c.CreateCommand();
        q.Transaction = transaction;
        q.CommandText =
          "SELECT r.id FROM runs r JOIN level_sessions l ON l.id=r.level_session_id WHERE l.app_session_id IN ("
          + AddParameters(q, "@app", appSessionIds, start, count)
          + ") AND "
          + condition;
        using SqliteDataReader reader = q.ExecuteReader();
        while (reader.Read())
          output.Add(reader.GetString(0));
      }
    );
  }

  // SQLite limits bound parameters per statement; stay well under the oldest default (999).
  private const int ParameterBatchSize = 500;

  private static void ForEachBatch(IReadOnlyList<string> values, System.Action<int, int> run)
  {
    for (int start = 0; start < values.Count; start += ParameterBatchSize)
      run(start, System.Math.Min(ParameterBatchSize, values.Count - start));
  }

  private static string AddParameters(
    SqliteCommand command,
    string prefix,
    IReadOnlyList<string> values,
    int start,
    int count
  )
  {
    var names = new string[count];
    for (int index = 0; index < count; index++)
    {
      names[index] = prefix + index;
      command.Parameters.AddWithValue(names[index], values[start + index]);
    }
    return string.Join(",", names);
  }

  public static List<RunRecord> ListByLevelSession(string id, int offset, int limit)
  {
    var result = new List<RunRecord>();
    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteCommand q = c.CreateCommand();
    q.CommandText = Select + " WHERE r.level_session_id=@id ORDER BY r.run_index ASC LIMIT @limit OFFSET @offset";
    q.Parameters.AddWithValue("@id", id);
    q.Parameters.AddWithValue("@limit", limit);
    q.Parameters.AddWithValue("@offset", offset);
    using SqliteDataReader x = q.ExecuteReader();
    while (x.Read())
      result.Add(Read(x));
    PopulateMetadata(result);
    return result;
  }

  public static List<RunRecord> ListByLogicalLevel(
    string id,
    IReadOnlyList<string> appSessionIds,
    int offset,
    int limit
  )
  {
    var result = new List<RunRecord>();
    if (appSessionIds == null || appSessionIds.Count == 0)
      return result;
    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteCommand q = c.CreateCommand();
    var appSessionParameters = new List<string>(appSessionIds.Count);
    for (int index = 0; index < appSessionIds.Count; index++)
    {
      string parameter = "@app" + index;
      appSessionParameters.Add(parameter);
      q.Parameters.AddWithValue(parameter, appSessionIds[index]);
    }
    q.CommandText =
      Select
      + " WHERE l.level_id=@id AND l.app_session_id IN ("
      + string.Join(",", appSessionParameters)
      + ") ORDER BY r.started_at_utc ASC,r.id ASC LIMIT @limit OFFSET @offset";
    q.Parameters.AddWithValue("@id", id);
    q.Parameters.AddWithValue("@limit", limit);
    q.Parameters.AddWithValue("@offset", offset);
    using SqliteDataReader x = q.ExecuteReader();
    while (x.Read())
      result.Add(Read(x));
    PopulateMetadata(result);
    return result;
  }

  // What other features keep about the runs, apart from the runs table.
  private static void PopulateMetadata(IList<RunRecord> runs)
  {
    MicrophoneRecordingRepository.PopulateMetadata(runs);
    FeatureRegistry.WebcamRecording?.Store?.PopulateMetadata(runs, Main.Settings.WebcamRetentionDays);
    RenderedVideoRepository.PopulateMetadata(runs);
    YouTubeRepository.PopulateMetadata(runs);
  }

  public static StoredReplayRun GetReplayRun(string runId)
  {
    if (string.IsNullOrWhiteSpace(runId))
      return null;

    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteCommand q = c.CreateCommand();
    q.CommandText =
      @"
SELECT r.id,r.level_session_id,g.tuf_level_id,g.adofai_path,g.level_tile_count,
       r.start_tile,r.last_tile,r.result,a.input_csv,a.hit_context_csv,a.metadata_json,
       g.gameplay_hash,g.gameplay_hash_version,r.judgment_difficulty,r.no_fail_mode,
       a.engine_id,a.format_version,r.replay_unavailable_reason,g.gameplay_hash_v5
FROM runs r
JOIN level_sessions l ON l.id=r.level_session_id
JOIN levels g ON g.id=l.level_id
LEFT JOIN replay_artifacts a ON a.run_id=r.id
WHERE r.id=@id
LIMIT 1";
    q.Parameters.AddWithValue("@id", runId);
    using SqliteDataReader r = q.ExecuteReader();
    if (!r.Read())
      return null;

    return new StoredReplayRun
    {
      Id = r.GetString(0),
      LevelSessionId = r.GetString(1),
      TufLevelId = DbValue.NullableInt(r, 2),
      LevelPath = r.GetString(3),
      LevelTileCount = r.GetInt32(4),
      StartTile = r.GetInt32(5),
      LastTile = DbValue.NullableInt(r, 6),
      Result = r.GetString(7),
      InputCsv = r.IsDBNull(8) ? null : ReplayArtifactStorage.Decode((byte[])r.GetValue(8)),
      HitContextCsv = r.IsDBNull(9) ? null : ReplayArtifactStorage.Decode((byte[])r.GetValue(9)),
      MetaJson = DbValue.NullableString(r, 10),
      GameplayHash = r.IsDBNull(11) ? null : (byte[])r.GetValue(11),
      GameplayHashVersion = DbValue.NullableInt(r, 12),
      JudgmentDifficulty = ReadDifficulty(r, 13),
      NoFailMode = r.GetInt32(14) != 0,
      EngineId = DbValue.NullableString(r, 15),
      FormatVersion = r.IsDBNull(16) ? 0 : r.GetInt32(16),
      ReplayUnavailableReason = DbValue.NullableString(r, 17),
      GameplayHashV5 = r.IsDBNull(18) ? null : (byte[])r.GetValue(18),
    };
  }

  /// <summary>Reads only what judgment timelines need, without the input payload.</summary>
  public static List<StoredJudgmentTimelineSource> GetJudgmentTimelineSources(IReadOnlyList<string> runIds)
  {
    var result = new List<StoredJudgmentTimelineSource>();
    if (runIds == null || runIds.Count == 0)
      return result;

    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteCommand q = c.CreateCommand();
    var names = new string[runIds.Count];
    for (int i = 0; i < runIds.Count; i++)
    {
      names[i] = "@id" + i;
      q.Parameters.AddWithValue(names[i], runIds[i]);
    }
    q.CommandText =
      "SELECT r.id,r.result,r.judgment_system,a.metadata_json,a.hit_context_csv FROM runs r "
      + "LEFT JOIN replay_artifacts a ON a.run_id=r.id WHERE r.id IN ("
      + string.Join(",", names)
      + ")";
    using SqliteDataReader r = q.ExecuteReader();
    while (r.Read())
      result.Add(
        new StoredJudgmentTimelineSource
        {
          Id = r.GetString(0),
          Result = r.GetString(1),
          JudgmentSystem = (RunJudgmentSystem)r.GetInt32(2),
          MetaJson = DbValue.NullableString(r, 3),
          HitContextCsv = r.IsDBNull(4) ? null : ReplayArtifactStorage.Decode((byte[])r.GetValue(4)),
        }
      );
    return result;
  }

  // Every judgment column is 0. replay_artifacts has no judgment or result column, so it needs no alias.
  private const string NoJudgmentCounted =
    "judgment_overload=0 AND judgment_too_early=0 AND judgment_early=0 AND judgment_early_perfect=0 "
    + "AND judgment_perfect=0 AND judgment_perfect_minus=0 AND judgment_x_perfect=0 AND judgment_perfect_plus=0 "
    + "AND judgment_late_perfect=0 AND judgment_late=0 AND judgment_too_late=0 AND judgment_miss=0";

  /// <summary>Failed runs with saved hits but no judgment counted, which a failed run with a hit never has.</summary>
  public static List<string> ListFailedRunsWithoutJudgments()
  {
    var ids = new List<string>();
    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteCommand q = c.CreateCommand();
    q.CommandText =
      "SELECT r.id FROM runs r JOIN replay_artifacts a ON a.run_id=r.id "
      + "WHERE result='failed' AND r.hit_context_count>0 AND "
      + NoJudgmentCounted;
    using SqliteDataReader r = q.ExecuteReader();
    while (r.Read())
      ids.Add(r.GetString(0));
    return ids;
  }

  /// <summary>Sets rebuilt judgments on failed runs that still have none, in one transaction; returns how many changed.</summary>
  public static int SetMissingFailedRunJudgments(IReadOnlyList<RebuiltRunJudgments> runs)
  {
    if (runs == null || runs.Count == 0)
      return 0;

    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteTransaction transaction = c.BeginTransaction();
    using SqliteCommand q = c.CreateCommand();
    q.Transaction = transaction;
    q.CommandText =
      @"UPDATE runs SET
x_accuracy=@xAccuracy,judgment_overload=@overload,judgment_too_early=@tooEarly,judgment_early=@early,
judgment_early_perfect=@earlyPerfect,judgment_perfect=@perfect,judgment_perfect_minus=@perfectMinus,
judgment_x_perfect=@xPerfect,judgment_perfect_plus=@perfectPlus,judgment_late_perfect=@latePerfect,
judgment_late=@late,judgment_too_late=@tooLate,judgment_miss=@miss
WHERE id=@id AND result='failed' AND " + NoJudgmentCounted;
    SqliteParameter id = q.Parameters.Add("@id", SqliteType.Text);
    SqliteParameter xAccuracy = q.Parameters.Add("@xAccuracy", SqliteType.Real);
    SqliteParameter overload = q.Parameters.Add("@overload", SqliteType.Integer);
    SqliteParameter tooEarly = q.Parameters.Add("@tooEarly", SqliteType.Integer);
    SqliteParameter early = q.Parameters.Add("@early", SqliteType.Integer);
    SqliteParameter earlyPerfect = q.Parameters.Add("@earlyPerfect", SqliteType.Integer);
    SqliteParameter perfect = q.Parameters.Add("@perfect", SqliteType.Integer);
    SqliteParameter perfectMinus = q.Parameters.Add("@perfectMinus", SqliteType.Integer);
    SqliteParameter xPerfect = q.Parameters.Add("@xPerfect", SqliteType.Integer);
    SqliteParameter perfectPlus = q.Parameters.Add("@perfectPlus", SqliteType.Integer);
    SqliteParameter latePerfect = q.Parameters.Add("@latePerfect", SqliteType.Integer);
    SqliteParameter late = q.Parameters.Add("@late", SqliteType.Integer);
    SqliteParameter tooLate = q.Parameters.Add("@tooLate", SqliteType.Integer);
    SqliteParameter miss = q.Parameters.Add("@miss", SqliteType.Integer);

    int changed = 0;
    foreach (RebuiltRunJudgments run in runs)
    {
      JudgmentCounts counts = run.Counts ?? new JudgmentCounts();
      id.Value = run.RunId;
      xAccuracy.Value = DbValue.From(run.XAccuracy);
      overload.Value = counts.Overload;
      tooEarly.Value = counts.TooEarly;
      early.Value = counts.Early;
      earlyPerfect.Value = counts.EarlyPerfect;
      perfect.Value = counts.Perfect;
      perfectMinus.Value = counts.PerfectMinus;
      xPerfect.Value = counts.XPerfect;
      perfectPlus.Value = counts.PerfectPlus;
      latePerfect.Value = counts.LatePerfect;
      late.Value = counts.Late;
      tooLate.Value = counts.TooLate;
      miss.Value = counts.Miss;
      changed += DatabaseStore.ExecuteNonQueryWithLockRetry(q);
    }
    transaction.Commit();
    return changed;
  }

  public static void UpdateGameplayHashesIfMissing(string runId, GameplayChartHashes hashes)
  {
    if (string.IsNullOrWhiteSpace(runId) || hashes == null)
      return;

    using SqliteConnection c = DatabaseStore.OpenConnection();
    using SqliteCommand q = c.CreateCommand();
    q.CommandText = "SELECT l.level_id FROM runs r JOIN level_sessions l ON l.id=r.level_session_id WHERE r.id=@id";
    q.Parameters.AddWithValue("@id", runId);
    string levelId = q.ExecuteScalar() as string;
    LevelRepository.UpdateGameplayHashesIfMissing(levelId, hashes);
  }

  private const string Select =
    @"SELECT
r.id,l.app_session_id,r.level_session_id,g.tuf_level_id,r.run_index,r.started_at_utc,r.ended_at_utc,
g.level_tile_count,r.start_tile,r.last_tile,r.result,r.no_fail_mode,r.gameplay_start_song_position,
r.level_pitch_percent,r.effective_pitch,r.x_accuracy,r.judgment_difficulty,r.judgment_system,
r.judgment_overload,r.judgment_too_early,r.judgment_early,r.judgment_early_perfect,r.judgment_perfect,
r.judgment_perfect_minus,r.judgment_x_perfect,r.judgment_perfect_plus,
r.judgment_late_perfect,r.judgment_late,r.judgment_too_late,r.judgment_miss,
g.gameplay_hash,g.gameplay_hash_version,
r.input_count,r.hit_context_count,coalesce(length(a.input_csv),0),coalesce(length(a.hit_context_csv),0),
r.replay_unavailable_reason,a.run_id,a.engine_id,a.format_version,r.locked,g.gameplay_hash_v5
FROM runs r
JOIN level_sessions l ON l.id=r.level_session_id
JOIN levels g ON g.id=l.level_id
LEFT JOIN replay_artifacts a ON a.run_id=r.id";

  private static RunRecord Read(SqliteDataReader r) =>
    new RunRecord
    {
      Id = r.GetString(0),
      AppSessionId = r.GetString(1),
      LevelSessionId = r.GetString(2),
      TufLevelId = DbValue.NullableInt(r, 3),
      RunIndex = r.GetInt32(4),
      StartedAtUtc = r.GetString(5),
      EndedAtUtc = DbValue.NullableString(r, 6),
      LevelTileCount = r.GetInt32(7),
      StartTile = r.GetInt32(8),
      LastTile = DbValue.NullableInt(r, 9),
      Result = r.GetString(10),
      NoFailMode = r.GetInt32(11) != 0,
      GameplayStartSongPosition = DbValue.NullableDouble(r, 12),
      LevelPitchPercent = DbValue.NullableInt(r, 13),
      EffectivePitch = DbValue.NullableFloat(r, 14),
      XAccuracy = DbValue.NullableFloat(r, 15),
      JudgmentDifficulty = ReadDifficulty(r, 16),
      JudgmentSystem = (RunJudgmentSystem)r.GetInt32(17),
      JudgmentCounts = new JudgmentCounts
      {
        Overload = r.GetInt32(18),
        TooEarly = r.GetInt32(19),
        Early = r.GetInt32(20),
        EarlyPerfect = r.GetInt32(21),
        Perfect = r.GetInt32(22),
        PerfectMinus = r.GetInt32(23),
        XPerfect = r.GetInt32(24),
        PerfectPlus = r.GetInt32(25),
        LatePerfect = r.GetInt32(26),
        Late = r.GetInt32(27),
        TooLate = r.GetInt32(28),
        Miss = r.GetInt32(29),
      },
      GameplayHash = r.IsDBNull(30) ? null : (byte[])r.GetValue(30),
      GameplayHashVersion = DbValue.NullableInt(r, 31),
      InputCount = r.GetInt32(32),
      HitContextCount = r.GetInt32(33),
      InputCsvBytes = r.GetInt64(34),
      HitContextCsvBytes = r.GetInt64(35),
      ReplayUnavailableReason = ResolveReplayUnavailableReason(
        DbValue.NullableString(r, 36),
        !r.IsDBNull(37),
        DbValue.NullableString(r, 38),
        r.IsDBNull(39) ? 0 : r.GetInt32(39)
      ),
      ReplayPlayable =
        string.IsNullOrWhiteSpace(DbValue.NullableString(r, 36))
        && !r.IsDBNull(37)
        && string.Equals(DbValue.NullableString(r, 38), ReplayFormat.EngineId, System.StringComparison.Ordinal)
        && !r.IsDBNull(39)
        && r.GetInt32(39) == ReplayFormat.FormatVersion,
      Locked = r.GetInt32(40) != 0,
      GameplayHashV5 = r.IsDBNull(41) ? null : (byte[])r.GetValue(41),
    };

  private static string ResolveReplayUnavailableReason(
    string storedReason,
    bool hasArtifact,
    string engineId,
    int formatVersion
  )
  {
    if (!string.IsNullOrWhiteSpace(storedReason))
      return storedReason;
    if (!hasArtifact)
      return ReplayUnavailableReasons.PayloadMissing;
    if (!string.Equals(engineId, ReplayFormat.EngineId, System.StringComparison.Ordinal))
      return ReplayUnavailableReasons.UnsupportedEngine;
    return formatVersion == ReplayFormat.FormatVersion ? null : ReplayUnavailableReasons.UnsupportedFormat;
  }

  private static RunJudgmentDifficulty? ReadDifficulty(SqliteDataReader reader, int index)
  {
    int? value = DbValue.NullableInt(reader, index);
    if (
      !value.HasValue
      || value.Value < (int)RunJudgmentDifficulty.Lenient
      || value.Value > (int)RunJudgmentDifficulty.Strict
    )
      return null;
    return (RunJudgmentDifficulty)value.Value;
  }
}
