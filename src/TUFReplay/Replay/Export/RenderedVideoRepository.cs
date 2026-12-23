using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using TUFReplay.Activity.Models;
using TUFReplay.Activity.Repositories;
using DatabaseStore = TUFReplay.Shared.Database.Database;

namespace TUFReplay.Replay.Export;

internal sealed class RenderedVideoRecord
{
  public string RunId;
  public string Path;
  public int Width;
  public int Height;

  /// <summary>Null for a video from before it was kept.</summary>
  public int? FrameRate;
  public string RenderedAtUtc;
}

/// <summary>Remembers the video last made from each run, so it can be used after the game restarts.</summary>
internal static class RenderedVideoRepository
{
  /// <summary>False when the run was deleted while its video was made.</summary>
  public static bool Save(string runId, string path, int width, int height, int frameRate)
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText =
      @"INSERT OR REPLACE INTO rendered_videos(run_id,path,width,height,frame_rate,rendered_at_utc)
SELECT id,@path,@width,@height,@rate,@at FROM runs WHERE id=@run";
    command.Parameters.AddWithValue("@run", runId);
    command.Parameters.AddWithValue("@path", path);
    command.Parameters.AddWithValue("@width", width);
    command.Parameters.AddWithValue("@height", height);
    command.Parameters.AddWithValue("@rate", frameRate);
    command.Parameters.AddWithValue("@at", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
    return DatabaseStore.ExecuteNonQueryWithLockRetry(command) != 0;
  }

  /// <summary>Null when no video was made from the run. The file may have been moved since.</summary>
  public static RenderedVideoRecord Get(string runId)
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText =
      "SELECT run_id,path,width,height,frame_rate,rendered_at_utc FROM rendered_videos WHERE run_id=@run";
    command.Parameters.AddWithValue("@run", runId);
    using SqliteDataReader reader = command.ExecuteReader();
    return reader.Read()
      ? new RenderedVideoRecord
      {
        RunId = reader.GetString(0),
        Path = reader.GetString(1),
        Width = reader.GetInt32(2),
        Height = reader.GetInt32(3),
        FrameRate = reader.IsDBNull(4) ? (int?)null : reader.GetInt32(4),
        RenderedAtUtc = reader.GetString(5),
      }
      : null;
  }

  public static void PopulateMetadata(IList<RunRecord> runs) =>
    RunRecordLookup.Fill(
      runs,
      "SELECT run_id,path FROM rendered_videos",
      (row, run) => run.HasRenderedVideo = File.Exists(row.GetString(1))
    );
}
