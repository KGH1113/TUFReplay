using System;

namespace TUFReplay.YouTube.Models;

/// <summary>Older links and links past the retention limit may have no channel details.</summary>
internal sealed class YouTubeChannelRecord
{
  public string Id;
  public string Title;
  public string Handle;
  public string AvatarUrl;

  public bool Identified => !string.IsNullOrWhiteSpace(Id) && !string.IsNullOrWhiteSpace(Title);

  /// <summary>Google no longer accepts the link. The channel stays, to say which one to link again.</summary>
  public bool Expired;

  public bool LooksLike(YouTubeChannelRecord other) =>
    Id == other.Id && Title == other.Title && Handle == other.Handle && AvatarUrl == other.AvatarUrl;
}

/// <summary>A run's video on YouTube, as YouTube last described it.</summary>
public sealed class YouTubeVideoRecord
{
  public string RunId;
  public string VideoId;
  public string Title;
  public string Privacy;

  /// <summary>The channel it is on. Null for a video of the first builds that could upload.</summary>
  public string ChannelId;
  public string ChannelTitle;
  public string UploadedAtUtc;

  public string Url => "https://youtu.be/" + VideoId;

  public bool LooksLike(YouTubeVideoRecord other) =>
    VideoId == other.VideoId && Title == other.Title && Privacy == other.Privacy && ChannelTitle == other.ChannelTitle;
}

/// <summary>What the person decided about the video. It is sent to YouTube exactly as it is here.</summary>
internal sealed class VideoDetails
{
  public string Title;
  public string Description;
  public string[] Tags;
  public string CategoryId;
  public string Privacy;
  public bool MadeForKids;
}

/// <summary>An upload that has not finished, with what it takes to continue it after a restart.</summary>
internal sealed class UnfinishedUpload
{
  public string Id;
  public string RunId;

  /// <summary>What the companion calls the run's level, to show the upload away from its run.</summary>
  public string LevelName;
  public string ChannelId;
  public VideoFile File;
  public VideoDetails Details;

  /// <summary>Null when YouTube picks the picture itself.</summary>
  public VideoThumbnail Thumbnail;

  /// <summary>Where YouTube keeps what has arrived, or null before it opened one. Lasts about a week.</summary>
  public string SessionUrl;
  public long UploadedBytes;

  /// <summary>Known once the video is on YouTube and only its picture is missing.</summary>
  public string VideoId;
  public DateTime StartedAtUtc;
}
