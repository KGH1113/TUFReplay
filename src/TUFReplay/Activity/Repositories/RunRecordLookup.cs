using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using TUFReplay.Activity.Models;
using DatabaseStore = TUFReplay.Shared.Database.Database;

namespace TUFReplay.Activity.Repositories;

/// <summary>Adds what a per-run table knows to a list of runs, without one query for each run.</summary>
internal static class RunRecordLookup
{
  // SQLite limits bound parameters per statement; stay well under the oldest default (999).
  private const int BatchSize = 400;

  /// <param name="select">A query without its WHERE. Its first column is the run's ID.</param>
  public static void Fill(IList<RunRecord> runs, string select, Action<SqliteDataReader, RunRecord> read)
  {
    if (runs.Count == 0)
      return;
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    for (int start = 0; start < runs.Count; start += BatchSize)
    {
      int count = Math.Min(BatchSize, runs.Count - start);
      var batch = new Dictionary<string, RunRecord>(count, StringComparer.Ordinal);
      var names = new string[count];
      using SqliteCommand command = connection.CreateCommand();
      for (int index = 0; index < count; index++)
      {
        RunRecord run = runs[start + index];
        batch[run.Id] = run;
        names[index] = "@run" + index;
        command.Parameters.AddWithValue(names[index], run.Id);
      }
      command.CommandText = select + " WHERE run_id IN (" + string.Join(",", names) + ")";
      using SqliteDataReader reader = command.ExecuteReader();
      while (reader.Read())
        read(reader, batch[reader.GetString(0)]);
    }
  }
}
