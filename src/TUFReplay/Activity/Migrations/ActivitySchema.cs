using System;
using Microsoft.Data.Sqlite;

namespace TUFReplay.Activity.Migrations;

public static partial class ActivitySchema
{
  public const int ApplicationId = 0x54554652;
  public const int Version = 1;

  public static void Ensure(SqliteConnection connection)
  {
    ReadHeader(connection, out int applicationId, out int version);
    if (applicationId == 0 && version == 0)
    {
      CreateCurrent(connection);
      EnsureRunStateTables(connection);
      EnsureRunVideoTables(connection);
      return;
    }

    if (applicationId != ApplicationId || version != Version)
      throw new InvalidOperationException(
        "Unsupported TUFReplay activity database. applicationId=" + applicationId + ", version=" + version
      );
    EnsureAdditiveColumns(connection);
    EnsureRunStateTables(connection);
    EnsureRunVideoTables(connection);
    EnsureRunReasons(connection);
  }

  // Columns added after version 1 shipped. They are optional with defaults, so the
  // version stays 1 and older builds can still open the file (they ignore the column).
  private static void EnsureAdditiveColumns(SqliteConnection connection)
  {
    AddColumnIfMissing(connection, "runs", "locked", "INTEGER NOT NULL DEFAULT 0");
    // V5 gameplay hash, next to the V4 hash that older builds still read.
    AddColumnIfMissing(connection, "levels", "gameplay_hash_v5", "BLOB");
  }

  private static void AddColumnIfMissing(SqliteConnection connection, string table, string column, string definition)
  {
    if (HasColumn(connection, table, column))
      return;
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "ALTER TABLE " + table + " ADD COLUMN " + column + " " + definition + ";";
    command.ExecuteNonQuery();
  }

  private static bool HasColumn(SqliteConnection connection, string table, string column)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "PRAGMA table_info(" + table + ");";
    using SqliteDataReader reader = command.ExecuteReader();
    while (reader.Read())
      if (string.Equals(reader.GetString(1), column, StringComparison.Ordinal))
        return true;
    return false;
  }

  public static bool IsCurrent(SqliteConnection connection)
  {
    ReadHeader(connection, out int applicationId, out int version);
    return applicationId == ApplicationId && version == Version;
  }

  internal static void ReadHeader(SqliteConnection connection, out int applicationId, out int version)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "PRAGMA application_id;";
    applicationId = Convert.ToInt32(command.ExecuteScalar());
    command.CommandText = "PRAGMA user_version;";
    version = Convert.ToInt32(command.ExecuteScalar());
  }

  internal static void Validate(SqliteConnection connection)
  {
    using SqliteCommand command = connection.CreateCommand();
    // quick_check verifies page and record structure in O(N) without the full index
    // cross-check. The database grows with every run and this runs at mod start.
    command.CommandText = "PRAGMA quick_check;";
    if (!string.Equals(Convert.ToString(command.ExecuteScalar()), "ok", StringComparison.OrdinalIgnoreCase))
      throw new InvalidOperationException("TUFReplay activity database integrity check failed.");

    command.CommandText = "PRAGMA foreign_key_check;";
    using SqliteDataReader violations = command.ExecuteReader();
    if (violations.Read())
      throw new InvalidOperationException("TUFReplay activity database contains a foreign-key violation.");
  }
}
