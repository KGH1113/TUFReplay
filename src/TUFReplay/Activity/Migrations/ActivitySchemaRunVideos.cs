using Microsoft.Data.Sqlite;

namespace TUFReplay.Activity.Migrations;

public static partial class ActivitySchema
{
  // The video made from a run, and where it was uploaded. Added after version 1 shipped, so the
  // tables are created in place: older builds still open the file, and their run deletes still
  // cascade here because the foreign keys live in these tables.
  //
  // youtube_channels holds nothing secret: the refresh token is in the system's credential store.
  // session_url lets whoever has it finish that one upload for about a week, and nothing else.
  // An unfinished upload's picture has its own table, because the upload is written every few seconds.
  // refreshed_at_utc is when YouTube last told the row again, and empty as long as it only did once.
  private static void EnsureRunVideoTables(SqliteConnection connection)
  {
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText =
      @"CREATE TABLE IF NOT EXISTS rendered_videos (
  run_id TEXT PRIMARY KEY REFERENCES runs(id) ON DELETE CASCADE,
  path TEXT NOT NULL,
  width INTEGER NOT NULL,
  height INTEGER NOT NULL,
  rendered_at_utc TEXT NOT NULL,
  frame_rate INTEGER
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS youtube_channels (
  client_id TEXT PRIMARY KEY,
  channel_id TEXT,
  title TEXT,
  handle TEXT,
  avatar_url TEXT,
  expired INTEGER NOT NULL DEFAULT 0,
  linked_at_utc TEXT NOT NULL,
  refreshed_at_utc TEXT
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS youtube_videos (
  run_id TEXT PRIMARY KEY REFERENCES runs(id) ON DELETE CASCADE,
  video_id TEXT NOT NULL,
  title TEXT NOT NULL,
  privacy TEXT NOT NULL,
  channel_title TEXT,
  uploaded_at_utc TEXT NOT NULL,
  channel_id TEXT,
  refreshed_at_utc TEXT
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS youtube_unfinished_uploads (
  run_id TEXT PRIMARY KEY REFERENCES runs(id) ON DELETE CASCADE,
  upload_id TEXT NOT NULL,
  level_name TEXT NOT NULL,
  channel_id TEXT,
  path TEXT NOT NULL,
  size_bytes INTEGER NOT NULL,
  modified_at_utc TEXT NOT NULL,
  details_json TEXT NOT NULL,
  session_url TEXT,
  uploaded_bytes INTEGER NOT NULL DEFAULT 0,
  video_id TEXT,
  started_at_utc TEXT
) WITHOUT ROWID;
CREATE TABLE IF NOT EXISTS youtube_unfinished_thumbnails (
  upload_id TEXT PRIMARY KEY,
  run_id TEXT NOT NULL REFERENCES runs(id) ON DELETE CASCADE,
  image BLOB NOT NULL
);";
    command.ExecuteNonQuery();
    AddColumnIfMissing(connection, "rendered_videos", "frame_rate", "INTEGER");
    AddColumnIfMissing(connection, "youtube_unfinished_uploads", "video_id", "TEXT");
    AddColumnIfMissing(connection, "youtube_unfinished_uploads", "started_at_utc", "TEXT");
    AddColumnIfMissing(connection, "youtube_channels", "refreshed_at_utc", "TEXT");
    AddColumnIfMissing(connection, "youtube_videos", "channel_id", "TEXT");
    AddColumnIfMissing(connection, "youtube_videos", "refreshed_at_utc", "TEXT");
  }
}
