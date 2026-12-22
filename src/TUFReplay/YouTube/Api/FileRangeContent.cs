using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;

namespace TUFReplay.YouTube.Api;

/// <summary>
/// Streams one range of an open file as a request body. It reads into a buffer its owner reuses, so
/// uploading gigabytes does not leave garbage that would make the game stutter.
/// </summary>
internal sealed class FileRangeContent : HttpContent
{
  private readonly FileStream _file;
  private readonly long _offset;
  private readonly long _length;
  private readonly byte[] _buffer;
  private readonly Action<int> _sent;

  /// <param name="sent">Called after each piece with its size. Throwing from it stops the request.</param>
  public FileRangeContent(
    FileStream file,
    long offset,
    long length,
    long total,
    string contentType,
    byte[] buffer,
    Action<int> sent
  )
  {
    _file = file;
    _offset = offset;
    _length = length;
    _buffer = buffer;
    _sent = sent;
    Headers.ContentType = new MediaTypeHeaderValue(contentType);
    Headers.ContentLength = length;
    Headers.ContentRange = new ContentRangeHeaderValue(offset, offset + length - 1, total);
  }

  protected override async Task SerializeToStreamAsync(Stream stream, TransportContext context)
  {
    _file.Seek(_offset, SeekOrigin.Begin);
    long remaining = _length;
    while (remaining > 0)
    {
      int count = Read((int)Math.Min(_buffer.Length, remaining));
      await stream.WriteAsync(_buffer, 0, count).ConfigureAwait(false);
      remaining -= count;
      _sent(count);
    }
  }

  // Trouble with the disk must not look like trouble with the connection, which is tried again.
  private int Read(int count)
  {
    try
    {
      int read = _file.Read(_buffer, 0, count);
      if (read > 0)
        return read;
    }
    catch (IOException exception)
    {
      throw new YouTubeException(YouTubeErrors.VideoMissing, exception.Message, exception);
    }
    throw new YouTubeException(YouTubeErrors.VideoChanged, "The rendered video became shorter.");
  }

  protected override bool TryComputeLength(out long length)
  {
    length = _length;
    return true;
  }
}
