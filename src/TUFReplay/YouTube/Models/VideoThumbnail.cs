namespace TUFReplay.YouTube.Models;

/// <summary>
/// The picture people see before they play a video. The companion makes it from a moment of the
/// video or from an image, and it goes to YouTube as it arrives here.
/// </summary>
internal sealed class VideoThumbnail
{
  /// <summary>YouTube takes this much for every kind of video, and for most of them far more.</summary>
  public const int MaximumBytes = 2 * 1024 * 1024;

  private static readonly byte[] Jpeg = { 0xFF, 0xD8, 0xFF };
  private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47 };

  public byte[] Image { get; }
  public string ContentType { get; }

  private VideoThumbnail(byte[] image, string contentType)
  {
    Image = image;
    ContentType = contentType;
  }

  public static VideoThumbnail Read(byte[] image)
  {
    // YouTube takes these two. It looks at the bytes and not at the name, and so does this.
    string contentType =
      StartsWith(image, Jpeg) ? "image/jpeg"
      : StartsWith(image, Png) ? "image/png"
      : null;
    if (contentType == null || image.Length > MaximumBytes)
      throw new YouTubeException(YouTubeErrors.ThumbnailInvalid, "A thumbnail is a JPEG or PNG of up to 2 MB.");
    return new VideoThumbnail(image, contentType);
  }

  private static bool StartsWith(byte[] image, byte[] signature)
  {
    if (image.Length < signature.Length)
      return false;
    for (int index = 0; index < signature.Length; index++)
      if (image[index] != signature[index])
        return false;
    return true;
  }
}
