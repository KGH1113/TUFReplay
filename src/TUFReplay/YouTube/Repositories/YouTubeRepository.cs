using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json;
using TUFReplay.Activity.Models;
using TUFReplay.Activity.Repositories;
using TUFReplay.Shared.Database;
using TUFReplay.YouTube.Models;
using DatabaseStore = TUFReplay.Shared.Database.Database;

namespace TUFReplay.YouTube.Repositories;

/// <summary>What TUFReplay remembers about YouTube: the linked channel, uploaded videos and an unfinished upload.</summary>
internal static class YouTubeRepository
{
  /// <summary>
  /// What YouTube told has to be read again or deleted after this long, by its rules for apps
  /// (https://developers.google.com/youtube/terms/developer-policies, III.E.4).
  /// </summary>
  public static readonly TimeSpan KeepAtMost = TimeSpan.FromDays(30);

  private const string ChannelReadAt = "COALESCE(refreshed_at_utc,linked_at_utc)";
  private const string VideoReadAt = "COALESCE(refreshed_at_utc,uploaded_at_utc)";

  public static YouTubeChannelRecord LoadChannel(string clientId)
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText =
      "SELECT channel_id,title,handle,avatar_url,expired FROM youtube_channels WHERE client_id=@client";
    command.Parameters.AddWithValue("@client", clientId);
    using SqliteDataReader reader = command.ExecuteReader();
    return reader.Read()
      ? new YouTubeChannelRecord
      {
        Id = DbValue.NullableString(reader, 0),
        Title = DbValue.NullableString(reader, 1),
        Handle = DbValue.NullableString(reader, 2),
        AvatarUrl = DbValue.NullableString(reader, 3),
        Expired = reader.GetInt32(4) != 0,
      }
      : null;
  }

  public static void SaveChannel(string clientId, YouTubeChannelRecord channel)
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText =
      @"INSERT OR REPLACE INTO youtube_channels(client_id,channel_id,title,handle,avatar_url,expired,linked_at_utc)
VALUES(@client,@channel,@title,@handle,@avatar,0,@at)";
    command.Parameters.AddWithValue("@client", clientId);
    command.Parameters.AddWithValue("@channel", DbValue.From(channel.Id));
    command.Parameters.AddWithValue("@title", DbValue.From(channel.Title));
    command.Parameters.AddWithValue("@handle", DbValue.From(channel.Handle));
    command.Parameters.AddWithValue("@avatar", DbValue.From(channel.AvatarUrl));
    command.Parameters.AddWithValue("@at", Text(DateTime.UtcNow));
    DatabaseStore.ExecuteNonQueryWithLockRetry(command);
  }

  /// <summary>A session-only link replaces any saved link, leaving videos and unfinished uploads alone.</summary>
  public static void ForgetChannel(string clientId)
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "DELETE FROM youtube_channels WHERE client_id=@client";
    command.Parameters.AddWithValue("@client", clientId);
    DatabaseStore.ExecuteNonQueryWithLockRetry(command);
  }

  /// <summary>Whether what is known about the linked channel was read before <paramref name="time"/>.</summary>
  public static bool IsChannelOlderThan(string clientId, DateTime time)
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "SELECT 1 FROM youtube_channels WHERE client_id=@client AND " + ChannelReadAt + "<@time";
    command.Parameters.AddWithValue("@client", clientId);
    command.Parameters.AddWithValue("@time", Text(time));
    return command.ExecuteScalar() != null;
  }

  /// <summary>Takes over what YouTube says about the linked channel now.</summary>
  public static void RefreshChannel(string clientId, YouTubeChannelRecord channel)
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText =
      @"UPDATE youtube_channels SET channel_id=@channel,title=@title,handle=@handle,avatar_url=@avatar,refreshed_at_utc=@at
WHERE client_id=@client";
    command.Parameters.AddWithValue("@client", clientId);
    command.Parameters.AddWithValue("@channel", DbValue.From(channel.Id));
    command.Parameters.AddWithValue("@title", DbValue.From(channel.Title));
    command.Parameters.AddWithValue("@handle", DbValue.From(channel.Handle));
    command.Parameters.AddWithValue("@avatar", DbValue.From(channel.AvatarUrl));
    command.Parameters.AddWithValue("@at", Text(DateTime.UtcNow));
    DatabaseStore.ExecuteNonQueryWithLockRetry(command);
  }

  /// <summary>
  /// Forgets channels that were read before <paramref name="time"/>. Keep a row for the current
  /// credential so the player can still revoke it after its channel details are gone.
  /// </summary>
  /// <returns>Whether there was anything to forget.</returns>
  public static bool ForgetChannelsOlderThan(string clientId, DateTime time)
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteTransaction transaction = connection.BeginTransaction();
    using SqliteCommand command = connection.CreateCommand();
    command.Transaction = transaction;
    command.CommandText =
      "DELETE FROM youtube_channels WHERE (expired<>0 OR client_id IS NOT @client) AND "
      + ChannelReadAt
      + @"<@time;
UPDATE youtube_channels SET channel_id=NULL,title=NULL,handle=NULL,avatar_url=NULL
WHERE COALESCE(channel_id,title,handle,avatar_url) IS NOT NULL AND "
      + ChannelReadAt
      + "<@time;";
    command.Parameters.AddWithValue("@client", DbValue.From(clientId));
    command.Parameters.AddWithValue("@time", Text(time));
    int changed = command.ExecuteNonQuery();
    transaction.Commit();
    return changed > 0;
  }

  public static void MarkChannelExpired(string clientId)
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "UPDATE youtube_channels SET expired=1 WHERE client_id=@client";
    command.Parameters.AddWithValue("@client", clientId);
    DatabaseStore.ExecuteNonQueryWithLockRetry(command);
  }

  /// <summary>Deletes everything that came from YouTube, as its rules ask for once access is taken back.</summary>
  public static void Forget(string clientId)
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteTransaction transaction = connection.BeginTransaction();
    using SqliteCommand command = connection.CreateCommand();
    command.Transaction = transaction;
    command.CommandText =
      @"DELETE FROM youtube_channels WHERE client_id=@client;
DELETE FROM youtube_videos;
DELETE FROM youtube_unfinished_uploads;
DELETE FROM youtube_unfinished_thumbnails;";
    command.Parameters.AddWithValue("@client", clientId);
    command.ExecuteNonQuery();
    transaction.Commit();
  }

  /// <summary>False when the run was deleted while its video was uploading.</summary>
  public static bool SaveVideo(YouTubeVideoRecord video)
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText =
      @"INSERT OR REPLACE INTO youtube_videos(run_id,video_id,title,privacy,channel_id,channel_title,uploaded_at_utc)
SELECT id,@video,@title,@privacy,@channel,@channelTitle,@at FROM runs WHERE id=@run";
    command.Parameters.AddWithValue("@run", video.RunId);
    command.Parameters.AddWithValue("@video", video.VideoId);
    command.Parameters.AddWithValue("@title", video.Title);
    command.Parameters.AddWithValue("@privacy", video.Privacy);
    command.Parameters.AddWithValue("@channel", DbValue.From(video.ChannelId));
    command.Parameters.AddWithValue("@channelTitle", DbValue.From(video.ChannelTitle));
    command.Parameters.AddWithValue("@at", video.UploadedAtUtc);
    return DatabaseStore.ExecuteNonQueryWithLockRetry(command) != 0;
  }

  /// <summary>The videos that were read before <paramref name="time"/>, the oldest first.</summary>
  public static List<YouTubeVideoRecord> LoadVideosOlderThan(DateTime time)
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = SelectVideos + " WHERE " + VideoReadAt + "<@time ORDER BY " + VideoReadAt;
    command.Parameters.AddWithValue("@time", Text(time));
    using SqliteDataReader reader = command.ExecuteReader();
    var videos = new List<YouTubeVideoRecord>();
    while (reader.Read())
      videos.Add(ReadVideo(reader));
    return videos;
  }

  /// <summary>
  /// Takes over what YouTube says about videos now, and forgets the ones it no longer has. A run that
  /// got another video in the meantime keeps that one.
  /// </summary>
  public static void RefreshVideos(IEnumerable<YouTubeVideoRecord> current, IEnumerable<YouTubeVideoRecord> gone)
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteTransaction transaction = connection.BeginTransaction();
    using SqliteCommand update = connection.CreateCommand();
    update.Transaction = transaction;
    update.CommandText =
      @"UPDATE youtube_videos SET title=@title,privacy=@privacy,channel_id=@channel,channel_title=@channelTitle,refreshed_at_utc=@at
WHERE run_id=@run AND video_id=@video";
    foreach (YouTubeVideoRecord video in current)
    {
      update.Parameters.Clear();
      update.Parameters.AddWithValue("@run", video.RunId);
      update.Parameters.AddWithValue("@video", video.VideoId);
      update.Parameters.AddWithValue("@title", video.Title);
      update.Parameters.AddWithValue("@privacy", video.Privacy);
      update.Parameters.AddWithValue("@channel", DbValue.From(video.ChannelId));
      update.Parameters.AddWithValue("@channelTitle", DbValue.From(video.ChannelTitle));
      update.Parameters.AddWithValue("@at", Text(DateTime.UtcNow));
      update.ExecuteNonQuery();
    }
    using SqliteCommand delete = connection.CreateCommand();
    delete.Transaction = transaction;
    delete.CommandText = "DELETE FROM youtube_videos WHERE run_id=@run AND video_id=@video";
    foreach (YouTubeVideoRecord video in gone)
    {
      delete.Parameters.Clear();
      delete.Parameters.AddWithValue("@run", video.RunId);
      delete.Parameters.AddWithValue("@video", video.VideoId);
      delete.ExecuteNonQuery();
    }
    transaction.Commit();
  }

  /// <summary>Forgets the videos that were read before <paramref name="time"/> and returns how many.</summary>
  public static int DeleteVideosOlderThan(DateTime time)
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "DELETE FROM youtube_videos WHERE " + VideoReadAt + "<@time";
    command.Parameters.AddWithValue("@time", Text(time));
    return DatabaseStore.ExecuteNonQueryWithLockRetry(command);
  }

  /// <summary>The run's video on YouTube, or null when it has none.</summary>
  public static YouTubeVideoRecord LoadVideo(string runId)
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = SelectVideos + " WHERE run_id=@run";
    command.Parameters.AddWithValue("@run", runId);
    using SqliteDataReader reader = command.ExecuteReader();
    return reader.Read() ? ReadVideo(reader) : null;
  }

  public static void PopulateMetadata(IList<RunRecord> runs) =>
    RunRecordLookup.Fill(runs, SelectVideos, (row, run) => run.YouTubeVideo = ReadVideo(row));

  private const string SelectVideos =
    "SELECT run_id,video_id,title,privacy,channel_id,channel_title,uploaded_at_utc FROM youtube_videos";

  private static YouTubeVideoRecord ReadVideo(SqliteDataReader row) =>
    new YouTubeVideoRecord
    {
      RunId = row.GetString(0),
      VideoId = row.GetString(1),
      Title = row.GetString(2),
      Privacy = row.GetString(3),
      ChannelId = DbValue.NullableString(row, 4),
      ChannelTitle = DbValue.NullableString(row, 5),
      UploadedAtUtc = row.GetString(6),
    };

  /// <summary>Remembers the upload that is running. There is only ever one, so it replaces any other.</summary>
  public static void SaveUnfinished(UnfinishedUpload upload)
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteTransaction transaction = connection.BeginTransaction();
    using SqliteCommand command = connection.CreateCommand();
    command.Transaction = transaction;
    command.CommandText =
      @"DELETE FROM youtube_unfinished_uploads;
DELETE FROM youtube_unfinished_thumbnails WHERE upload_id<>@upload;
INSERT INTO youtube_unfinished_uploads(
  run_id,upload_id,level_name,channel_id,path,size_bytes,modified_at_utc,details_json,session_url,uploaded_bytes,video_id,
  started_at_utc
) SELECT id,@upload,@level,@channel,@path,@size,@modified,@details,@session,@uploaded,@video,@started FROM runs WHERE id=@run;";
    command.Parameters.AddWithValue("@run", upload.RunId);
    command.Parameters.AddWithValue("@upload", upload.Id);
    command.Parameters.AddWithValue("@level", upload.LevelName);
    command.Parameters.AddWithValue("@channel", DbValue.From(upload.ChannelId));
    command.Parameters.AddWithValue("@path", upload.File.Path);
    command.Parameters.AddWithValue("@size", upload.File.Size);
    command.Parameters.AddWithValue("@modified", upload.File.ModifiedAtUtc);
    command.Parameters.AddWithValue("@details", JsonConvert.SerializeObject(upload.Details));
    command.Parameters.AddWithValue("@session", DbValue.From(upload.SessionUrl));
    command.Parameters.AddWithValue("@uploaded", upload.UploadedBytes);
    command.Parameters.AddWithValue("@video", DbValue.From(upload.VideoId));
    command.Parameters.AddWithValue("@started", Text(upload.StartedAtUtc));
    command.ExecuteNonQuery();
    transaction.Commit();
  }

  /// <summary>Keeps the upload's picture, if it has one. Called once, since it does not change on the way.</summary>
  public static void SaveThumbnail(UnfinishedUpload upload)
  {
    if (upload.Thumbnail == null)
      return;
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText =
      @"INSERT OR REPLACE INTO youtube_unfinished_thumbnails(upload_id,run_id,image)
SELECT @upload,id,@image FROM runs WHERE id=@run";
    command.Parameters.AddWithValue("@upload", upload.Id);
    command.Parameters.AddWithValue("@run", upload.RunId);
    command.Parameters.AddWithValue("@image", upload.Thumbnail.Image);
    DatabaseStore.ExecuteNonQueryWithLockRetry(command);
  }

  public static UnfinishedUpload LoadUnfinished()
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText =
      @"SELECT upload_id,u.run_id,level_name,channel_id,path,size_bytes,modified_at_utc,details_json,session_url,
  uploaded_bytes,video_id,started_at_utc,image
FROM youtube_unfinished_uploads u LEFT JOIN youtube_unfinished_thumbnails USING(upload_id) LIMIT 1";
    using SqliteDataReader reader = command.ExecuteReader();
    return reader.Read()
      ? new UnfinishedUpload
      {
        Id = reader.GetString(0),
        RunId = reader.GetString(1),
        LevelName = reader.GetString(2),
        ChannelId = DbValue.NullableString(reader, 3),
        File = new VideoFile
        {
          Path = reader.GetString(4),
          Size = reader.GetInt64(5),
          ModifiedAtUtc = reader.GetString(6),
        },
        Details = JsonConvert.DeserializeObject<VideoDetails>(reader.GetString(7)),
        SessionUrl = DbValue.NullableString(reader, 8),
        UploadedBytes = reader.GetInt64(9),
        VideoId = DbValue.NullableString(reader, 10),
        StartedAtUtc = Time(DbValue.NullableString(reader, 11)) ?? DateTime.UtcNow,
        Thumbnail = reader.IsDBNull(12) ? null : VideoThumbnail.Read(reader.GetFieldValue<byte[]>(12)),
      }
      : null;
  }

  public static void DeleteUnfinished(string uploadId)
  {
    using SqliteConnection connection = DatabaseStore.OpenConnection();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText =
      @"DELETE FROM youtube_unfinished_uploads WHERE upload_id=@upload;
DELETE FROM youtube_unfinished_thumbnails WHERE upload_id=@upload;";
    command.Parameters.AddWithValue("@upload", uploadId);
    DatabaseStore.ExecuteNonQueryWithLockRetry(command);
  }

  // Always the same length and in UTC, so that SQLite can compare them as text.
  internal static string Text(DateTime time) => time.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);

  private static DateTime? Time(string text) =>
    DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime time)
      ? time.ToUniversalTime()
      : (DateTime?)null;
}
