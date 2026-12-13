using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using TUFReplay.Replay.Models;

namespace TUFReplay.Activity.Migrations;

public static partial class ActivitySchema
{
  // The runs table's CHECK allowed only the replay-unavailable reasons version 1 shipped with, so a
  // run marked with a later one (the input_* reasons of the native input capture) was not saved at
  // all. SQLite cannot change a CHECK in place, so the table is rebuilt once with this build's
  // definition. The version stays 1: the columns are the same, and older builds still open the file.
  private static void EnsureRunReasons(SqliteConnection connection)
  {
    string sql = ReadTableSql(connection, "runs");
    if (sql == null || AllowsEveryReason(sql))
      return;
    try
    {
      int runs = RebuildRunsTable(connection);
      Main.Instance?.Log("[Database] Runs can now be saved with every replay-unavailable reason. runs=" + runs);
    }
    catch (Exception exception)
    {
      // Rolled back: runs with the newer reasons still cannot be saved, everything else works.
      Main.Instance?.Log("[Database] Could not widen the runs table's reason check: " + exception.Message);
    }
  }

  private static bool AllowsEveryReason(string tableSql)
  {
    foreach (string reason in ReplayUnavailableReasons.All)
      if (tableSql.IndexOf("'" + reason + "'", StringComparison.Ordinal) < 0)
        return false;
    return true;
  }

  // SQLite's steps for any other table change (sqlite.org/lang_altertable.html#otheralter): with
  // foreign keys off, make the new table, copy the rows, drop the old table, give the new one its
  // name and make its indexes again, in one transaction. With foreign keys on, dropping runs would
  // delete the replays and mod states of every run with it.
  private static int RebuildRunsTable(SqliteConnection connection)
  {
    bool foreignKeys = ReadPragma(connection, "foreign_keys") != 0;
    Execute(connection, null, "PRAGMA foreign_keys=OFF;");
    try
    {
      if (ReadPragma(connection, "foreign_keys") != 0)
        throw new InvalidOperationException("Foreign keys stayed on.");
      using SqliteTransaction transaction = connection.BeginTransaction();
      List<string> indexes = ReadIndexSql(connection, transaction, "runs");
      Execute(connection, transaction, RunsTableSql("runs_rebuild"));
      string columns = SharedColumns(connection, transaction, "runs", "runs_rebuild");
      int copied = Execute(
        connection,
        transaction,
        "INSERT INTO runs_rebuild(" + columns + ") SELECT " + columns + " FROM runs;"
      );
      Execute(connection, transaction, "DROP TABLE runs;");
      Execute(connection, transaction, "ALTER TABLE runs_rebuild RENAME TO runs;");
      foreach (string index in indexes)
        Execute(connection, transaction, index);
      if (HasForeignKeyViolation(connection, transaction))
        throw new InvalidOperationException("The rebuilt runs table broke a foreign key.");
      transaction.Commit();
      return copied;
    }
    finally
    {
      Execute(connection, null, foreignKeys ? "PRAGMA foreign_keys=ON;" : "PRAGMA foreign_keys=OFF;");
    }
  }

  private static string ReadTableSql(SqliteConnection connection, string table)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "SELECT sql FROM sqlite_master WHERE type='table' AND name=@name";
    command.Parameters.AddWithValue("@name", table);
    return command.ExecuteScalar() as string;
  }

  // The table's own indexes and triggers; the ones SQLite makes for its keys have no SQL.
  private static List<string> ReadIndexSql(SqliteConnection connection, SqliteTransaction transaction, string table)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.Transaction = transaction;
    command.CommandText =
      "SELECT sql FROM sqlite_master WHERE tbl_name=@table AND type IN ('index','trigger') AND sql IS NOT NULL";
    command.Parameters.AddWithValue("@table", table);
    var statements = new List<string>();
    using SqliteDataReader reader = command.ExecuteReader();
    while (reader.Read())
      statements.Add(reader.GetString(0) + ";");
    return statements;
  }

  // Copied by name: a column added in place (locked) sits at the end of an older table.
  private static string SharedColumns(
    SqliteConnection connection,
    SqliteTransaction transaction,
    string from,
    string to
  )
  {
    HashSet<string> source = new HashSet<string>(ReadColumns(connection, transaction, from), StringComparer.Ordinal);
    var shared = new List<string>();
    foreach (string column in ReadColumns(connection, transaction, to))
      if (source.Contains(column))
        shared.Add("\"" + column + "\"");
    return string.Join(",", shared);
  }

  private static List<string> ReadColumns(SqliteConnection connection, SqliteTransaction transaction, string table)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.Transaction = transaction;
    command.CommandText = "PRAGMA table_info(" + table + ");";
    var columns = new List<string>();
    using SqliteDataReader reader = command.ExecuteReader();
    while (reader.Read())
      columns.Add(reader.GetString(1));
    return columns;
  }

  private static bool HasForeignKeyViolation(SqliteConnection connection, SqliteTransaction transaction)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.Transaction = transaction;
    command.CommandText = "PRAGMA foreign_key_check;";
    using SqliteDataReader reader = command.ExecuteReader();
    return reader.Read();
  }

  private static int ReadPragma(SqliteConnection connection, string name)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "PRAGMA " + name + ";";
    return Convert.ToInt32(command.ExecuteScalar());
  }

  private static int Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.Transaction = transaction;
    command.CommandText = sql;
    return command.ExecuteNonQuery();
  }
}
