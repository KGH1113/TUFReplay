using System;
using Newtonsoft.Json.Linq;

namespace TUFReplay.YouTube.Api;

/// <summary>YouTube answered a request with an error. <see cref="Reason"/> is its own name for it.</summary>
internal sealed class YouTubeApiException : Exception
{
  public int StatusCode { get; }
  public string Reason { get; }

  public YouTubeApiException(int statusCode, string reason, string message)
    : base("HTTP " + statusCode + (reason == null ? "" : ", " + reason) + (message == null ? "" : ": " + message))
  {
    StatusCode = statusCode;
    Reason = reason;
  }

  /// <summary>Reads Google's error body: {"error":{"message":…,"errors":[{"reason":…}],"details":[…]}}.</summary>
  public static YouTubeApiException From(int statusCode, JObject body)
  {
    JToken error = body?["error"];
    string message = HttpJson.Text(error, "message");
    string reason =
      HttpJson.Text((error as JObject)?["errors"] is JArray errors && errors.Count > 0 ? errors[0] : null, "reason")
      ?? HttpJson.Text(error, "status");
    return new YouTubeApiException(statusCode, IsDailyLimit(error, message) ? DailyLimit : reason, message);
  }

  private const string DailyLimit = "quotaExceeded";

  // A channel can only change so many thumbnails in a day, although YouTube calls it a rate.
  private const string ThumbnailLimit = "uploadRateLimitExceeded";

  // Google's newer quotas answer "too many requests" for both a minute's and a day's limit. Only the
  // first is worth waiting for, and the unit tells them apart: "1/min/{project}" or "1/d/{project}".
  private static bool IsDailyLimit(JToken error, string message)
  {
    if ((error as JObject)?["details"] is JArray details)
      foreach (JToken detail in details)
        if (HttpJson.Text((detail as JObject)?["metadata"], "quota_unit")?.StartsWith("1/d/") == true)
          return true;
    return message != null
      && message.StartsWith("Quota exceeded", StringComparison.OrdinalIgnoreCase)
      && message.IndexOf("per day", StringComparison.OrdinalIgnoreCase) >= 0;
  }

  /// <summary>YouTube wants the same request later: it is overloaded, or too many came at once.</summary>
  public bool IsTemporary
  {
    get
    {
      if (Reason == DailyLimit || Reason == ThumbnailLimit)
        return false;
      switch (StatusCode)
      {
        case 408:
        case 429:
        case 500:
        case 502:
        case 503:
        case 504:
          return true;
        default:
          return Reason == "rateLimitExceeded" || Reason == "userRateLimitExceeded" || Reason == "backendError";
      }
    }
  }

  /// <summary>
  /// The error in TUFReplay's words. Reasons: https://developers.google.com/youtube/v3/docs/errors.
  /// </summary>
  public YouTubeException Describe() => new YouTubeException(Code(), Message, this);

  private string Code()
  {
    switch (Reason)
    {
      case DailyLimit:
      case "dailyLimitExceeded":
        return YouTubeErrors.QuotaExceeded;
      case "uploadLimitExceeded":
      case ThumbnailLimit:
        return YouTubeErrors.UploadLimitReached;
      case "youtubeSignupRequired":
        return YouTubeErrors.ChannelMissing;
      case "insufficientPermissions":
        return YouTubeErrors.PermissionMissing;
      case "accessNotConfigured":
        return YouTubeErrors.ApiDisabled;
      case "invalidTitle":
        return YouTubeErrors.TitleInvalid;
      case "invalidDescription":
        return YouTubeErrors.DescriptionInvalid;
      case "invalidTags":
        return YouTubeErrors.TagsInvalid;
      case "invalidCategoryId":
      case "invalidVideoMetadata":
      case "invalidFilename":
      case "forbiddenPrivacySetting":
        return YouTubeErrors.DetailsRejected;
      case "invalidImage":
      case "mediaBodyRequired":
      case "uploadTooLarge":
        return YouTubeErrors.ThumbnailInvalid;
    }
    if (IsTemporary)
      return YouTubeErrors.ConnectionLost;
    return StatusCode == 401 ? YouTubeErrors.LinkExpired
      : StatusCode == 403 ? YouTubeErrors.Forbidden
      : YouTubeErrors.UploadRejected;
  }
}
