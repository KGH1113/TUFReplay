using System;
using System.Text;
using TUFReplay.YouTube.Models;

namespace TUFReplay.YouTube.Uploads;

/// <summary>
/// YouTube's limits for what a person writes about a video, checked before anything is sent. The
/// companion shows the same limits while typing. Text that breaks one is refused, never cut:
/// YouTube's rules leave the final say about the text to the person.
/// </summary>
internal static class VideoDetailsRules
{
  public const int MaximumTitleLength = 100;
  public const int MaximumDescriptionBytes = 5000;
  public const int MaximumTagsLength = 500;

  public static void Check(VideoDetails details)
  {
    if (string.IsNullOrWhiteSpace(details?.Title) || details.Title.Length > MaximumTitleLength)
      throw new YouTubeException(YouTubeErrors.TitleInvalid, "A title needs 1 to 100 characters.");
    if (HasAngleBracket(details.Title))
      throw new YouTubeException(YouTubeErrors.TitleInvalid, "A title cannot contain < or >.");
    if (details.Description == null || Encoding.UTF8.GetByteCount(details.Description) > MaximumDescriptionBytes)
      throw new YouTubeException(YouTubeErrors.DescriptionInvalid, "A description can take up to 5,000 bytes.");
    if (HasAngleBracket(details.Description))
      throw new YouTubeException(YouTubeErrors.DescriptionInvalid, "A description cannot contain < or >.");
    if (
      details.Tags == null
      || Array.Exists(details.Tags, tag => string.IsNullOrWhiteSpace(tag) || HasAngleBracket(tag))
      || TagsLength(details.Tags) > MaximumTagsLength
    )
      throw new YouTubeException(YouTubeErrors.TagsInvalid, "Tags can take up to 500 characters together.");
    if (details.Privacy != "public" && details.Privacy != "unlisted" && details.Privacy != "private")
      throw new YouTubeException(YouTubeErrors.DetailsRejected, "Choose public, unlisted or private.");
    if (!int.TryParse(details.CategoryId, out int category) || category <= 0)
      throw new YouTubeException(YouTubeErrors.DetailsRejected, "Choose a category.");
  }

  /// <summary>YouTube counts the commas between tags, and the quotes around a tag with a space in it.</summary>
  internal static int TagsLength(string[] tags)
  {
    int length = Math.Max(0, tags.Length - 1);
    foreach (string tag in tags)
      length += tag.Length + (tag.IndexOf(' ') >= 0 ? 2 : 0);
    return length;
  }

  private static bool HasAngleBracket(string text) => text.IndexOf('<') >= 0 || text.IndexOf('>') >= 0;
}
