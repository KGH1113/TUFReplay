using Microsoft.Data.Sqlite;
using TUFReplay.Activity.Migrations;
using TUFReplay.Activity.Models;
using TUFReplay.Activity.Repositories;
using TUFReplay.Shared.Database;
using static TestFixture;

// The web page sends its history requests together, and the IPC runs each on its own thread.
// Microsoft.Data.Sqlite's connection pool can hand one connection to two of those threads, which
// crashes macOS's system SQLite, so the databases must not use the pool.
internal static class DatabaseConcurrencySuite
{
  private const int Threads = 32;
  private const int ReadsPerThread = 40;

  internal static void RunAll(string root)
  {
    TestConnectionsAreNotPooled(root);
    TestHistoryReadsFromManyThreads(root);
  }

  private static void TestConnectionsAreNotPooled(string root)
  {
    ActivityDatabaseSuite.SetDatabasePath(Path.Combine(root, "unpooled.sqlite"));
    using (SqliteConnection activity = Database.OpenConnection())
      Assert(!Pooled(activity), "The activity database still opens pooled connections.");
    using (SqliteConnection microphone = MicrophoneDatabase.OpenConnection())
      Assert(!Pooled(microphone), "The microphone database still opens pooled connections.");
    Console.WriteLine("PASS database connections are not pooled");
  }

  private static void TestHistoryReadsFromManyThreads(string root)
  {
    ActivityDatabaseSuite.SetDatabasePath(Path.Combine(root, "concurrent-history.sqlite"));
    using (SqliteConnection connection = Database.OpenConnection())
    {
      ActivitySchema.Ensure(connection);
      using SqliteCommand command = connection.CreateCommand();
      command.CommandText =
        @"INSERT INTO app_sessions(id,started_at_utc,ended_at_utc,recorder_utc_offset_minutes)
VALUES('app','2026-12-07T00:00:00Z',NULL,0);
INSERT INTO levels(id,identity_key,source_kind,adofai_path,first_seen_at_utc,last_seen_at_utc)
VALUES('level','local:test',0,'test.adofai','2026-12-07T00:00:00Z','2026-12-07T00:00:00Z');
INSERT INTO level_sessions(id,level_id,app_session_id,opened_at_utc,closed_at_utc)
VALUES('level-session','level','app','2026-12-07T00:00:00Z',NULL);
INSERT INTO runs(id,level_session_id,run_index,started_at_utc,result)
VALUES('run','level-session',0,'2026-12-07T00:00:00Z','failed');";
      command.ExecuteNonQuery();
    }

    Exception failure = null;
    int wrong = 0;
    var threads = new List<Thread>(Threads);
    for (int i = 0; i < Threads; i++)
    {
      threads.Add(
        new Thread(() =>
        {
          try
          {
            for (int read = 0; read < ReadsPerThread; read++)
            {
              List<AppSession> sessions = AppSessionRepository.ListWithRuns(0, 20);
              if (sessions.Count != 1 || sessions[0].Id != "app")
                Interlocked.Increment(ref wrong);
            }
          }
          catch (Exception exception)
          {
            Interlocked.CompareExchange(ref failure, exception, null);
          }
        })
      );
    }
    threads.ForEach(thread => thread.Start());
    threads.ForEach(thread => thread.Join());

    Assert(failure == null, "A history read failed while others ran: " + failure);
    Assert(wrong == 0, "History reads from many threads returned wrong sessions.");
    Console.WriteLine("PASS history reads from many threads at once");
  }

  private static bool Pooled(SqliteConnection connection) =>
    new SqliteConnectionStringBuilder(connection.ConnectionString).Pooling;
}
