using System;

namespace TUFReplay.YouTube;

/// <summary>
/// What went wrong, as codes the companion turns into words and the next step. The message that
/// comes with a code is the technical detail, for its Details and the game log.
/// </summary>
internal static class YouTubeErrors
{
  public const string Unavailable = "youtube_unavailable";
  public const string Offline = "youtube_offline";
  public const string NotLinked = "youtube_not_linked";
  public const string LinkExpired = "youtube_link_expired";
  public const string CredentialsUnavailable = "youtube_credentials_unavailable";

  public const string SignInCancelled = "youtube_sign_in_cancelled";
  public const string SignInTimedOut = "youtube_sign_in_timeout";
  public const string SignInFailed = "youtube_sign_in_failed";
  public const string PermissionMissing = "youtube_permission_missing";
  public const string ChannelMissing = "youtube_channel_missing";

  public const string UploadBusy = "youtube_upload_busy";
  public const string UploadNotFound = "youtube_upload_not_found";
  public const string UploadFailed = "youtube_upload_failed";
  public const string UploadRejected = "youtube_upload_rejected";
  public const string ConnectionLost = "youtube_connection_lost";
  public const string QuotaExceeded = "youtube_quota_exceeded";
  public const string UploadLimitReached = "youtube_upload_limit_reached";
  public const string Forbidden = "youtube_forbidden";
  public const string ApiDisabled = "youtube_api_disabled";

  public const string TitleInvalid = "youtube_title_invalid";
  public const string DescriptionInvalid = "youtube_description_invalid";
  public const string TagsInvalid = "youtube_tags_invalid";
  public const string DetailsRejected = "youtube_details_rejected";
  public const string ThumbnailInvalid = "youtube_thumbnail_invalid";
  public const string VideoMissing = "youtube_video_missing";
  public const string VideoChanged = "youtube_video_changed";
}

internal sealed class YouTubeException : Exception
{
  public string Code { get; }

  public YouTubeException(string code, string message, Exception inner = null)
    : base(message, inner)
  {
    Code = code;
  }
}
