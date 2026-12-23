using System;
using System.IO;
using TUFReplay.YouTube.Models;

namespace TUFReplay.YouTube.Uploads;

/// <summary>
/// Puts together the picture the companion hands over in pieces. It keeps one: another one, or the
/// upload that takes it, ends the wait for the rest.
/// </summary>
internal sealed class ThumbnailInbox
{
  private readonly object _gate = new object();
  private string _id;
  private MemoryStream _picture;

  /// <param name="offset">Where the piece belongs. 0 starts a new picture.</param>
  public void Add(string id, int offset, string base64)
  {
    byte[] piece;
    try
    {
      piece = Convert.FromBase64String(base64 ?? "");
    }
    catch (FormatException exception)
    {
      throw new YouTubeException(YouTubeErrors.ThumbnailInvalid, exception.Message, exception);
    }
    lock (_gate)
    {
      if (offset == 0)
      {
        _id = id;
        _picture = new MemoryStream();
      }
      if (_id != id || _picture == null || _picture.Length != offset)
        throw new YouTubeException(YouTubeErrors.ThumbnailInvalid, "A piece of the thumbnail is missing.");
      if (_picture.Length + piece.Length > VideoThumbnail.MaximumBytes)
      {
        _picture = null;
        throw new YouTubeException(YouTubeErrors.ThumbnailInvalid, "The thumbnail is larger than 2 MB.");
      }
      _picture.Write(piece, 0, piece.Length);
    }
  }

  /// <summary>The whole picture, which is no longer kept here. Null without an ID: YouTube picks one.</summary>
  public VideoThumbnail Take(string id)
  {
    if (string.IsNullOrEmpty(id))
      return null;
    lock (_gate)
    {
      if (_id != id || _picture == null)
        throw new YouTubeException(YouTubeErrors.ThumbnailInvalid, "The thumbnail did not arrive.");
      byte[] image = _picture.ToArray();
      _picture = null;
      return VideoThumbnail.Read(image);
    }
  }
}
