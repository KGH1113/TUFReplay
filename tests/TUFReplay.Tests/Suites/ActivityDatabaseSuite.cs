using System.Reflection;
using System.Text;
using Microsoft.Data.Sqlite;
using TUFReplay.Activity.Charts;
using TUFReplay.Activity.Migrations;
using TUFReplay.Activity.Models;
using TUFReplay.Activity.Repositories;
using TUFReplay.Microphone.Repositories;
using TUFReplay.Replay.Models;
using TUFReplay.Shared.Database;
using static TestFixture;

internal static class ActivityDatabaseSuite
{
  internal static void RunAll(string root)
  {
    TestFreshSchemaAndAtomicArtifact(root);
    TestTufFilesStaySeparate(root);
    TestV4LevelsMoveToV5Identity(root);
    TestV5BackfillNeedsMatchingV4(root);
    TestV5ColumnIsAddedToExistingDatabase(root);
    TestLegacyV15Import(root);
    TestLegacyDatabaseReset(root);
    TestUnsupportedDatabasesArePreserved(root);
  }

  private static void TestTufFilesStaySeparate(string root)
  {
    string path = Path.Combine(root, "tuf-path-identity.sqlite");
    SetDatabasePath(path);
    using (SqliteConnection connection = Database.OpenConnection())
      ActivitySchema.Ensure(connection);

    string folder = Path.Combine(root, "downloads", "tuf-8068");
    string firstPath = Path.Combine(folder, "Merry Christmas.adofai");
    string secondPath = Path.Combine(folder, "EX", "Merry Christmas EX.adofai");
    byte[] hash = new byte[GameplayChartHash.HashSize];
    var first = new LevelRecord
    {
      SourceKind = LevelSourceKind.Tuf,
      TufLevelId = 8068,
      LevelPath = firstPath,
      GameplayHash = hash,
      GameplayHashVersion = GameplayChartHash.Version,
      FirstSeenAtUtc = "2026-01-01T00:00:00Z",
      LastSeenAtUtc = "2026-01-01T00:00:00Z",
    };
    var second = new LevelRecord
    {
      SourceKind = LevelSourceKind.Tuf,
      TufLevelId = 8068,
      LevelPath = secondPath,
      GameplayHash = hash,
      GameplayHashVersion = GameplayChartHash.Version,
      FirstSeenAtUtc = first.FirstSeenAtUtc,
      LastSeenAtUtc = first.LastSeenAtUtc,
    };

    string firstId = LevelRepository.ResolveOrCreate(first);
    string secondId = LevelRepository.ResolveOrCreate(second);
    Assert(firstId != secondId, "TUF charts with the same ID and hash were merged across file paths.");
    Assert(firstId == LevelRepository.ResolveOrCreate(first), "The same TUF file did not retain its identity.");
    Assert(
      LevelGroupIdentity.Create(8068, firstPath) != LevelGroupIdentity.Create(8068, secondPath),
      "TUF chart cards were grouped by forum ID alone."
    );
    Assert(
      LevelDisplayPath.RelativeToLevelFolder(8068, secondPath) == "EX/Merry Christmas EX.adofai",
      "The displayed TUF chart path is not relative to its downloaded level folder."
    );

    using (SqliteConnection connection = Database.OpenConnection())
    using (SqliteCommand command = connection.CreateCommand())
    {
      command.CommandText = "UPDATE levels SET identity_key=@legacy WHERE id=@id";
      command.Parameters.AddWithValue(
        "@legacy",
        "tuf:8068:" + GameplayChartHash.Version + ":" + Convert.ToBase64String(hash)
      );
      command.Parameters.AddWithValue("@id", firstId);
      command.ExecuteNonQuery();
    }
    Assert(
      LevelRepository.ResolveOrCreate(first) == firstId,
      "A matching TUF chart recorded before path-aware identity was duplicated."
    );
  }

  // A chart saved before V5 keeps one history: its V4 row takes the V5 identity, and
  // a VFX copy that differs only in song volume (another V4) joins the same row.
  private static void TestV4LevelsMoveToV5Identity(string root)
  {
    SetDatabasePath(Path.Combine(root, "v5-identity.sqlite"));
    using (SqliteConnection connection = Database.OpenConnection())
    {
      ActivitySchema.Ensure(connection);
      using SqliteCommand command = connection.CreateCommand();
      command.CommandText =
        "INSERT INTO app_sessions(id,started_at_utc,recorder_utc_offset_minutes) VALUES('app','2026-01-01T00:00:00Z',0)";
      command.ExecuteNonQuery();
    }

    string chart = Path.Combine(root, "quomo", "level.adofai");
    byte[] quiet = Filled(1);
    byte[] loud = Filled(2);
    byte[] v5 = Filled(3);
    string quietId = LevelRepository.ResolveOrCreate(Level(chart, quiet, null, "2026-01-01T00:00:00Z"));
    string loudId = LevelRepository.ResolveOrCreate(Level(chart, loud, null, "2026-01-02T00:00:00Z"));
    Assert(quietId != loudId, "Charts with different V4 hashes shared a row before V5.");
    AddSession("quiet-session", quietId);
    AddSession("loud-session", loudId);

    string merged = LevelRepository.ResolveOrCreate(Level(chart, loud, v5, "2026-01-03T00:00:00Z"));
    Assert(merged == loudId, "The V4 row of the opened chart did not take the V5 identity.");
    Assert(
      LevelRepository.ResolveOrCreate(Level(chart, quiet, v5, "2026-01-04T00:00:00Z")) == merged,
      "A chart with the same V5 did not join the existing row."
    );
    Assert(!LevelRepository.Exists(quietId), "The merged V4 row was left behind.");
    Assert(
      LevelSessionRepository.Get("quiet-session")?.LevelId == merged
        && LevelSessionRepository.Get("loud-session")?.LevelId == merged,
      "Sessions of the merged rows were not moved to the V5 row."
    );
    LevelSession session = LevelSessionRepository.Get("quiet-session");
    Assert(
      session.GameplayHashV5 != null && session.GameplayHashV5.SequenceEqual(v5),
      "The V5 hash was not stored on the level."
    );
    Assert(session.GameplayHash.SequenceEqual(loud), "The surviving row lost the V4 hash that older builds read.");

    string other = LevelRepository.ResolveOrCreate(Level(chart, quiet, Filled(4), "2026-01-05T00:00:00Z"));
    Assert(other != merged, "A chart with another V5 joined the row.");
  }

  private static void TestV5BackfillNeedsMatchingV4(string root)
  {
    SetDatabasePath(Path.Combine(root, "v5-backfill.sqlite"));
    using (SqliteConnection connection = Database.OpenConnection())
    {
      ActivitySchema.Ensure(connection);
      using SqliteCommand command = connection.CreateCommand();
      command.CommandText =
        "INSERT INTO app_sessions(id,started_at_utc,recorder_utc_offset_minutes) VALUES('app','2026-01-01T00:00:00Z',0)";
      command.ExecuteNonQuery();
    }

    string chart = Path.Combine(root, "backfill", "level.adofai");
    byte[] v4 = Filled(5);
    string levelId = LevelRepository.ResolveOrCreate(Level(chart, v4, null, "2026-01-01T00:00:00Z"));
    AddSession("backfill-session", levelId);

    string unchanged = LevelRepository.UpdateGameplayHashesIfMissing(
      levelId,
      new GameplayChartHashes(Filled(6), Filled(7))
    );
    Assert(unchanged == levelId, "Another chart's hashes moved the level.");
    Assert(LevelSessionRepository.Get("backfill-session").GameplayHashV5 == null, "Another chart supplied V5.");

    string filled = LevelRepository.UpdateGameplayHashesIfMissing(levelId, new GameplayChartHashes(v4, Filled(8)));
    LevelSession session = LevelSessionRepository.Get("backfill-session");
    Assert(filled == levelId && session.LevelId == levelId, "Filling V5 replaced the level row.");
    Assert(session.GameplayHashV5?.SequenceEqual(Filled(8)) == true, "The recorded file did not supply V5.");

    LevelRepository.UpdateGameplayHashesIfMissing(levelId, new GameplayChartHashes(v4, Filled(9)));
    Assert(
      LevelSessionRepository.Get("backfill-session").GameplayHashV5.SequenceEqual(Filled(8)),
      "A stored V5 was replaced."
    );
  }

  private static void TestV5ColumnIsAddedToExistingDatabase(string root)
  {
    SetDatabasePath(Path.Combine(root, "v5-column.sqlite"));
    using SqliteConnection connection = Database.OpenConnection();
    ActivitySchema.Ensure(connection);
    using (SqliteCommand command = connection.CreateCommand())
    {
      command.CommandText = "ALTER TABLE levels DROP COLUMN gameplay_hash_v5";
      command.ExecuteNonQuery();
    }
    ActivitySchema.Ensure(connection);
    ActivitySchema.ReadHeader(connection, out _, out int version);
    Assert(version == ActivitySchema.Version, "Adding the V5 column changed the schema version.");
    using SqliteCommand check = connection.CreateCommand();
    check.CommandText = "SELECT count(*) FROM pragma_table_info('levels') WHERE name='gameplay_hash_v5'";
    Assert(Convert.ToInt32(check.ExecuteScalar()) == 1, "An existing database did not get the V5 column.");
  }

  private static LevelRecord Level(string path, byte[] v4, byte[] v5, string seenAt) =>
    new LevelRecord
    {
      SourceKind = LevelSourceKind.Local,
      LevelPath = path,
      GameplayHash = v4,
      GameplayHashVersion = GameplayChartHash.Version,
      GameplayHashV5 = v5,
      FirstSeenAtUtc = seenAt,
      LastSeenAtUtc = seenAt,
    };

  private static void AddSession(string id, string levelId)
  {
    using SqliteConnection connection = Database.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText =
      "INSERT INTO level_sessions(id,level_id,app_session_id,opened_at_utc) VALUES(@id,@level,'app','2026-01-01T00:00:00Z')";
    command.Parameters.AddWithValue("@id", id);
    command.Parameters.AddWithValue("@level", levelId);
    command.ExecuteNonQuery();
  }

  private static byte[] Filled(byte value) => Enumerable.Repeat(value, GameplayChartHash.HashSize).ToArray();

  private static void TestFreshSchemaAndAtomicArtifact(string root)
  {
    string path = Path.Combine(root, "fresh-activity.sqlite");
    SetDatabasePath(path);
    using (SqliteConnection connection = Database.OpenConnection())
    {
      ActivitySchema.Ensure(connection);
      ActivitySchema.Validate(connection);
      ActivitySchema.ReadHeader(connection, out int applicationId, out int version);
      Assert(applicationId == ActivitySchema.ApplicationId, "Fresh activity database application ID is incorrect.");
      Assert(version == ActivitySchema.Version, "Fresh activity database schema version is incorrect.");
      Assert(
        string.Join(",", ReadUserTables(connection))
          == "app_sessions,level_sessions,levels,rendered_videos,replay_artifacts,run_events,run_state_shapes,"
            + "run_states,runs,youtube_channels,youtube_unfinished_thumbnails,youtube_unfinished_uploads,youtube_videos",
        "Fresh activity database contains an unexpected table."
      );
      InsertParents(connection);
    }

    Assert(!RunRepository.HasLegacyReplay(), "An empty database reported a legacy replay.");
    RunRepository.Save(CreateRun("run", 0, CreateArtifact()));
    StoredReplayRun stored = RunRepository.GetReplayRun("run");
    Assert(stored != null, "Saved replay run was not found.");
    Assert(stored.EngineId == ReplayFormat.EngineId, "Replay engine ID did not round-trip.");
    Assert(stored.FormatVersion == ReplayFormat.FormatVersion, "Replay format version did not round-trip.");
    Assert(stored.InputCsv.SequenceEqual(new byte[] { 1, 2, 3 }), "Replay input payload changed.");
    Assert(stored.HitContextCsv.SequenceEqual(new byte[] { 4, 5 }), "Replay hit payload changed.");
    Assert(stored.MetaJson == "{\"v\":1}", "Replay metadata changed.");
    Assert(RunRepository.Get("run")?.ReplayPlayable == true, "Current replay artifact was not marked playable.");
    TestCompressedReplayArtifacts(path);
    RunRecord activityRun = RunRepository.Get("run");
    Assert(
      activityRun?.JudgmentSystem == RunJudgmentSystem.ModernCompetitive,
      "Run judgment system did not round-trip."
    );
    Assert(
      activityRun.JudgmentCounts.PerfectMinus == 1
        && activityRun.JudgmentCounts.XPerfect == 2
        && activityRun.JudgmentCounts.PerfectPlus == 3,
      "Competitive judgment counts did not round-trip."
    );
    Assert(!RunRepository.HasLegacyReplay(), "A current replay artifact was treated as legacy.");

    using (SqliteConnection connection = Database.OpenConnection())
    using (SqliteCommand command = connection.CreateCommand())
    {
      command.CommandText =
        @"INSERT INTO runs(
  id,level_session_id,run_index,started_at_utc,result,input_count,hit_context_count,replay_unavailable_reason
) VALUES('empty-legacy','level-session',2,'2026-01-01T00:00:00Z','quit',0,0,'legacy_engine')";
      command.ExecuteNonQuery();
      Assert(!RunRepository.HasLegacyReplay(), "An empty run was treated as a legacy replay.");
      command.CommandText = "UPDATE runs SET hit_context_count=1 WHERE id='empty-legacy'";
      command.ExecuteNonQuery();
    }
    Assert(RunRepository.HasLegacyReplay(), "A legacy replay was not detected.");

    RunRecord invalid = CreateRun("atomic-failure", 1, CreateArtifact());
    invalid.ReplayArtifact.EngineId = null;
    AssertThrows<Exception>(() => RunRepository.Save(invalid), "Invalid replay artifact unexpectedly saved.");
    Assert(!RunRepository.Exists("atomic-failure"), "Failed artifact insert left its activity run behind.");
  }

  private static void TestLegacyV15Import(string root)
  {
    string directory = Path.Combine(root, "v15-import");
    Directory.CreateDirectory(directory);
    string main = Path.Combine(directory, "tufreplay.sqlite");
    string migrating = Path.Combine(directory, "tufreplay.0.2.migrating.sqlite");
    string backup = Path.Combine(directory, "tufreplay.pre-0.2.sqlite");
    CreateLegacyV15Database(main);
    using (SqliteConnection walConnection = OpenUnpooled(main))
    using (SqliteCommand walCommand = walConnection.CreateCommand())
    {
      walCommand.CommandText = "PRAGMA journal_mode=WAL";
      Assert(
        string.Equals(Convert.ToString(walCommand.ExecuteScalar()), "wal"),
        "Legacy test database did not enter WAL mode."
      );
    }
    string warning = null;

    LegacyActivityDatabaseTransition.EnsureCurrent(main, migrating, backup, message => warning = message);

    Assert(IsCurrentDatabase(main), "Schema v15 was not imported into the current database.");
    Assert(File.Exists(backup) && ReadUserVersion(backup) == 15, "Schema v15 source backup was not preserved.");
    Assert(CountRows(main, "runs") == 1, "Schema v15 activity run was not imported.");
    Assert(warning == null, "Schema v15 import emitted a destructive-reset warning.");
    using SqliteConnection connection = OpenUnpooled(main);
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "SELECT replay_unavailable_reason FROM runs WHERE id='legacy-run'";
    Assert(
      string.Equals(Convert.ToString(command.ExecuteScalar()), ReplayUnavailableReasons.LegacyEngine),
      "Schema v15 replay was not marked as legacy."
    );

    SetDatabasePath(main);
    Assert(
      MicrophoneRecordingRepository.ImportEmbeddedLegacyRecordings(backup) == 1,
      "Embedded microphone recording was not imported from a WAL-mode v15 backup."
    );
    Assert(
      CountRows(MicrophoneDatabase.DbPath, "microphone_recordings") == 1,
      "Imported microphone recording was not stored in the dedicated database."
    );
    Assert(MicrophoneRecordingRepository.RunExists("legacy-run"), "Imported recording lost its run.");
    Assert(MicrophoneRecordingRepository.GetByteLength("legacy-run") == 4, "Recording byte length is incorrect.");
    using (MemoryStream destination = new())
    {
      Assert(
        MicrophoneRecordingRepository.WriteTo("legacy-run", destination, CancellationToken.None, 4)?.ByteLength == 4,
        "Recording export did not return its metadata."
      );
      Assert(
        destination.ToArray().SequenceEqual(new byte[] { 9, 8, 7, 6 }),
        "Recording export changed the streamed bytes."
      );
    }
    using MemoryStream changedDestination = new();
    AssertThrows<InvalidDataException>(
      () => MicrophoneRecordingRepository.WriteTo("legacy-run", changedDestination, CancellationToken.None, 5),
      "Recording export accepted a changed byte length."
    );
  }

  private static void TestLegacyDatabaseReset(string root)
  {
    string directory = Path.Combine(root, "legacy-reset");
    Directory.CreateDirectory(directory);
    for (int version = 0; version <= LegacyActivityDatabaseTransition.MaximumDiscardedVersion; version++)
    {
      string path = Path.Combine(directory, "v" + version + ".sqlite");
      CreateLegacyV15Database(path, version);
      string warning = null;

      LegacyActivityDatabaseTransition.EnsureCurrent(
        path,
        path + ".migrating",
        path + ".backup",
        message => warning = message
      );

      Assert(IsCurrentDatabase(path), "Legacy schema v" + version + " was not replaced with the current schema.");
      Assert(CountRows(path, "runs") == 0, "Legacy schema v" + version + " retained activity runs.");
      Assert(
        warning != null && warning.Contains("schema v" + version),
        "Legacy schema v" + version + " did not emit a warning."
      );
    }
  }

  private static void TestUnsupportedDatabasesArePreserved(string root)
  {
    string unsupported = Path.Combine(root, "unsupported-v16.sqlite");
    CreateLegacyV15Database(unsupported, 16);
    AssertThrows<InvalidOperationException>(
      () =>
        LegacyActivityDatabaseTransition.EnsureCurrent(
          unsupported,
          unsupported + ".migrating",
          unsupported + ".backup"
        ),
      "Unsupported v16 database was silently initialized."
    );
    Assert(ReadUserVersion(unsupported) == 16, "Unsupported database was modified.");
    Assert(CountRows(unsupported, "runs") == 1, "Unsupported database lost activity data.");

    string corrupt = Path.Combine(root, "corrupt.sqlite");
    byte[] corruptBytes = { 1, 3, 3, 7, 9 };
    File.WriteAllBytes(corrupt, corruptBytes);
    AssertThrows<SqliteException>(
      () => LegacyActivityDatabaseTransition.EnsureCurrent(corrupt, corrupt + ".migrating", corrupt + ".backup"),
      "Corrupt database was silently initialized."
    );
    Assert(File.ReadAllBytes(corrupt).SequenceEqual(corruptBytes), "Corrupt source database was overwritten.");
  }

  private static RunRecord CreateRun(string id, int index, ReplayArtifact artifact)
  {
    return new RunRecord
    {
      Id = id,
      LevelSessionId = "level-session",
      RunIndex = index,
      StartedAtUtc = "2026-01-01T00:00:00Z",
      EndedAtUtc = "2026-01-01T00:01:00Z",
      Result = "cleared",
      NoFailMode = true,
      JudgmentDifficulty = RunJudgmentDifficulty.Normal,
      JudgmentSystem = RunJudgmentSystem.ModernCompetitive,
      JudgmentCounts = new JudgmentCounts
      {
        PerfectMinus = 1,
        XPerfect = 2,
        PerfectPlus = 3,
      },
      InputCount = artifact.InputCount,
      HitContextCount = artifact.HitContextCount,
      ReplayArtifact = artifact,
    };
  }

  private static void TestCompressedReplayArtifacts(string path)
  {
    var input = new StringBuilder();
    var hits = new StringBuilder();
    for (int i = 0; i < 20_000; i++)
    {
      input.Append(i * 1000L).Append(",32,").Append(i % 2).Append(",-1,0\n");
      hits.Append(i).Append(",3.14159").Append(i).Append(",0,1,0,0,1.5,2.5,0,0,0,3,").Append(i * 250L).Append('\n');
    }
    byte[] inputCsv = Encoding.UTF8.GetBytes(input.ToString());
    byte[] hitCsv = Encoding.UTF8.GetBytes(hits.ToString());
    ReplayArtifact artifact = CreateArtifact();
    artifact.InputCsv = inputCsv;
    artifact.HitContextCsv = hitCsv;
    RunRepository.Save(CreateRun("compressed-run", 1, artifact));

    using (SqliteConnection connection = Database.OpenConnection())
    using (SqliteCommand command = connection.CreateCommand())
    {
      command.CommandText = "SELECT input_csv, hit_context_csv FROM replay_artifacts WHERE run_id='compressed-run'";
      using SqliteDataReader reader = command.ExecuteReader();
      Assert(reader.Read(), "Compressed replay artifact was not stored.");
      byte[] storedInput = (byte[])reader[0];
      byte[] storedHits = (byte[])reader[1];
      Assert(
        storedInput[0] == 0x1f && storedInput[1] == 0x8b && storedInput.Length * 4 < inputCsv.Length,
        "Replay input CSV was not stored compressed."
      );
      Assert(storedHits.Length * 4 < hitCsv.Length, "Replay hit CSV was not stored compressed.");
    }

    StoredReplayRun stored = RunRepository.GetReplayRun("compressed-run");
    Assert(
      stored.InputCsv.SequenceEqual(inputCsv) && stored.HitContextCsv.SequenceEqual(hitCsv),
      "Compressed replay CSVs did not decode to the recorded bytes."
    );
    Assert(stored.FormatVersion == ReplayFormat.FormatVersion, "Storage compression changed the replay format.");

    // Rows written before compression keep loading unchanged.
    using (SqliteConnection connection = Database.OpenConnection())
    using (SqliteCommand command = connection.CreateCommand())
    {
      command.CommandText = "UPDATE replay_artifacts SET input_csv=@input WHERE run_id='compressed-run'";
      command.Parameters.AddWithValue("@input", inputCsv);
      command.ExecuteNonQuery();
    }
    Assert(
      RunRepository.GetReplayRun("compressed-run").InputCsv.SequenceEqual(inputCsv),
      "A raw pre-compression replay CSV no longer loads."
    );
    Console.WriteLine("PASS replay CSV blobs are stored compressed and legacy raw rows still load");
  }

  private static ReplayArtifact CreateArtifact()
  {
    return new ReplayArtifact
    {
      EngineId = ReplayFormat.EngineId,
      FormatVersion = ReplayFormat.FormatVersion,
      InputCount = 1,
      HitContextCount = 1,
      InputCsv = new byte[] { 1, 2, 3 },
      HitContextCsv = new byte[] { 4, 5 },
      MetadataJson = "{\"v\":1}",
    };
  }

  private static void InsertParents(SqliteConnection connection)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText =
      @"INSERT INTO app_sessions(id,started_at_utc,recorder_utc_offset_minutes)
VALUES('app','2026-01-01T00:00:00Z',0);
INSERT INTO levels(id,identity_key,source_kind,adofai_path,first_seen_at_utc,last_seen_at_utc)
VALUES('level','local:test',0,'test.adofai','2026-01-01T00:00:00Z','2026-01-01T00:00:00Z');
INSERT INTO level_sessions(id,level_id,app_session_id,opened_at_utc)
VALUES('level-session','level','app','2026-01-01T00:00:00Z');";
    command.ExecuteNonQuery();
  }

  private static void CreateLegacyV15Database(string path, int version = 15)
  {
    using SqliteConnection connection = OpenUnpooled(path);
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText =
      @"PRAGMA foreign_keys=ON;
CREATE TABLE app_sessions(
  id TEXT PRIMARY KEY,started_at_utc TEXT NOT NULL,ended_at_utc TEXT,
  recorder_time_zone_id TEXT,recorder_utc_offset_minutes INTEGER NOT NULL
);
CREATE TABLE levels(
  id TEXT PRIMARY KEY,identity_key TEXT NOT NULL UNIQUE,source_kind INTEGER NOT NULL,tuf_level_id INTEGER,
  adofai_path TEXT NOT NULL,gameplay_hash BLOB,gameplay_hash_version INTEGER,level_tile_count INTEGER NOT NULL DEFAULT 0,
  song TEXT,author TEXT,artist TEXT,metadata_state INTEGER NOT NULL DEFAULT 0,
  first_seen_at_utc TEXT NOT NULL,last_seen_at_utc TEXT NOT NULL
);
CREATE TABLE level_sessions(
  id TEXT PRIMARY KEY,level_id TEXT NOT NULL REFERENCES levels(id),app_session_id TEXT NOT NULL REFERENCES app_sessions(id),
  opened_at_utc TEXT NOT NULL,closed_at_utc TEXT
);
CREATE TABLE runs(
  id TEXT PRIMARY KEY,level_session_id TEXT NOT NULL REFERENCES level_sessions(id),run_index INTEGER NOT NULL,
  started_at_utc TEXT NOT NULL,ended_at_utc TEXT,start_tile INTEGER NOT NULL DEFAULT 0,last_tile INTEGER,
  result TEXT NOT NULL DEFAULT 'unknown',no_fail_mode INTEGER NOT NULL DEFAULT 0,
  gameplay_start_song_position REAL,level_pitch_percent INTEGER,effective_pitch REAL,x_accuracy REAL,
  judgment_difficulty INTEGER,judgment_overload INTEGER NOT NULL DEFAULT 0,judgment_too_early INTEGER NOT NULL DEFAULT 0,
  judgment_early INTEGER NOT NULL DEFAULT 0,judgment_early_perfect INTEGER NOT NULL DEFAULT 0,
  judgment_perfect INTEGER NOT NULL DEFAULT 0,judgment_late_perfect INTEGER NOT NULL DEFAULT 0,
  judgment_late INTEGER NOT NULL DEFAULT 0,judgment_too_late INTEGER NOT NULL DEFAULT 0,
  judgment_miss INTEGER NOT NULL DEFAULT 0,input_count INTEGER NOT NULL DEFAULT 0,
  hit_context_count INTEGER NOT NULL DEFAULT 0,input_csv BLOB NOT NULL DEFAULT X'',
  hit_context_csv BLOB NOT NULL DEFAULT X'',meta_json TEXT NOT NULL DEFAULT '{}'
);
CREATE TABLE microphone_recordings(
  run_id TEXT PRIMARY KEY REFERENCES runs(id) ON DELETE CASCADE,audio_wav BLOB NOT NULL,format TEXT NOT NULL,
  sample_rate INTEGER NOT NULL,channels INTEGER NOT NULL,frame_count INTEGER NOT NULL,device_id TEXT,
  capture_start_offset_us INTEGER NOT NULL DEFAULT 0,is_permanent INTEGER NOT NULL DEFAULT 0,expires_at_utc TEXT
);
INSERT INTO app_sessions VALUES('legacy-app','2026-01-01T00:00:00Z','2026-01-01T01:00:00Z','UTC',0);
INSERT INTO levels VALUES(
  'legacy-level','old-identity',0,NULL,'legacy.adofai',X'01020304',3,100,'Song','Author','Artist',1,
  '2026-01-01T00:00:00Z','2026-01-01T00:00:00Z'
);
INSERT INTO level_sessions VALUES(
  'legacy-session','legacy-level','legacy-app','2026-01-01T00:00:00Z','2026-01-01T01:00:00Z'
);
INSERT INTO runs(
  id,level_session_id,run_index,started_at_utc,ended_at_utc,start_tile,last_tile,result,no_fail_mode,
  gameplay_start_song_position,level_pitch_percent,effective_pitch,x_accuracy,judgment_difficulty,
  judgment_perfect,input_count,hit_context_count,input_csv,hit_context_csv,meta_json
) VALUES(
  'legacy-run','legacy-session',0,'2026-01-01T00:00:00Z','2026-01-01T00:01:00Z',0,100,'cleared',0,
  0.0,100,1.0,0.99,1,1,2,1,X'010203',X'0405','{""legacy"":true}'
);
INSERT INTO microphone_recordings VALUES(
  'legacy-run',X'09080706','wav/pcm16',48000,1,2,'legacy-device',123,1,NULL
);";
    command.ExecuteNonQuery();
    command.CommandText = "PRAGMA user_version=" + version;
    command.ExecuteNonQuery();
  }

  private static void CreateCurrentDatabase(string path)
  {
    using SqliteConnection connection = OpenUnpooled(path);
    ActivitySchema.Ensure(connection);
    ActivitySchema.Validate(connection);
  }

  private static bool IsCurrentDatabase(string path)
  {
    using SqliteConnection connection = OpenUnpooled(path);
    return ActivitySchema.IsCurrent(connection);
  }

  private static string[] ReadUserTables(SqliteConnection connection)
  {
    var result = new List<string>();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText =
      "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
    using SqliteDataReader reader = command.ExecuteReader();
    while (reader.Read())
      result.Add(reader.GetString(0));
    return result.ToArray();
  }

  private static int ReadUserVersion(string path)
  {
    using SqliteConnection connection = OpenUnpooled(path);
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "PRAGMA user_version";
    return Convert.ToInt32(command.ExecuteScalar());
  }

  private static int CountRows(string path, string table)
  {
    using SqliteConnection connection = OpenUnpooled(path);
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "SELECT count(*) FROM " + table;
    return Convert.ToInt32(command.ExecuteScalar());
  }

  private static SqliteConnection OpenUnpooled(string path)
  {
    var connection = new SqliteConnection("Data Source=" + path + ";Pooling=False");
    connection.Open();
    return connection;
  }

  internal static void SetDatabasePath(string path)
  {
    PropertyInfo property = typeof(Database).GetProperty("DbPath", BindingFlags.Public | BindingFlags.Static);
    property.SetValue(null, path);
    MicrophoneDatabase.Initialize(
      Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path) + ".microphones.sqlite")
    );
  }
}
