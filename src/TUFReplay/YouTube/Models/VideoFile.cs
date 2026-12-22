using System;
using System.Globalization;
using System.IO;

namespace TUFReplay.YouTube.Models;

/// <summary>
/// One video on disk as it was when its upload started. YouTube puts the parts of an interrupted
/// upload together, so it can only continue while the file is still the same.
/// </summary>
internal sealed class VideoFile
{
  public string Path;
  public long Size;
  public string ModifiedAtUtc;

  public string ContentType => ContentTypeOf(Path);

  /// <summary>Null when the file is gone or empty.</summary>
  public static VideoFile Read(string path)
  {
    try
    {
      var file = new FileInfo(path);
      return file.Exists && file.Length > 0
        ? new VideoFile
        {
          Path = path,
          Size = file.Length,
          ModifiedAtUtc = file.LastWriteTimeUtc.ToString("o", CultureInfo.InvariantCulture),
        }
        : null;
    }
    catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
    {
      return null;
    }
  }

  /// <summary>Opens the file to upload, after checking that it is still the one the upload started with.</summary>
  public FileStream Open()
  {
    VideoFile current = Read(Path);
    if (current == null)
      throw new YouTubeException(YouTubeErrors.VideoMissing, "The rendered video no longer exists: " + Path);
    if (current.Size != Size || current.ModifiedAtUtc != ModifiedAtUtc)
      throw new YouTubeException(YouTubeErrors.VideoChanged, "The rendered video changed: " + Path);
    try
    {
      return new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
    }
    catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
    {
      throw new YouTubeException(YouTubeErrors.VideoMissing, exception.Message, exception);
    }
  }

  internal static string ContentTypeOf(string path)
  {
    switch (System.IO.Path.GetExtension(path)?.ToLowerInvariant())
    {
      case ".webm":
        return "video/webm";
      case ".mov":
        return "video/quicktime";
      case ".mkv":
        return "video/x-matroska";
      default:
        return "video/mp4";
    }
  }
}
