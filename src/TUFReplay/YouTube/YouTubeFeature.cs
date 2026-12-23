using System;
using System.Net.Http;
using System.Threading;
using TUFReplay.Shared.Credentials;
using TUFReplay.Shared.Unity;
using TUFReplay.YouTube.Api;
using TUFReplay.YouTube.Auth;
using TUFReplay.YouTube.Retention;
using TUFReplay.YouTube.Uploads;
using UnityEngine;

namespace TUFReplay.YouTube;

/// <summary>
/// Uploads runs' videos to the player's own YouTube channel. The mod talks to Google and YouTube
/// itself: there is no server in between, and no token ever leaves the mod.
/// </summary>
public sealed class YouTubeFeature
{
  // Made by the first request, off the game thread: loading .NET's HTTP client takes a moment.
  private Lazy<HttpClient> _http;
  private StoredDataRefresh _refresh;

  internal YouTubeLink Link { get; private set; }
  internal YouTubeUploads Uploads { get; private set; }
  internal ThumbnailInbox Thumbnails { get; } = new ThumbnailInbox();

  public void Enable()
  {
    _http = new Lazy<HttpClient>(() => CreateHttpClient());
    var oauth = new GoogleOAuthApi(_http, YouTubeOAuthClient.ClientId, YouTubeOAuthClient.ClientSecret);
    var youTube = new YouTubeApi(_http);
    var access = new YouTubeAccess(CredentialStore.Create("YouTube:" + YouTubeOAuthClient.ClientId), oauth);
    string clientId = YouTubeOAuthClient.IsComplete ? YouTubeOAuthClient.ClientId : null;
    Link = new YouTubeLink(clientId, oauth, youTube, access, OpenBrowser);
    var pause = new GameplayPause();
    Uploads = new YouTubeUploads(
      Link,
      new ResumableUpload(youTube, Link.GetAccessTokenAsync, pause),
      new ThumbnailUpload(youTube, Link.GetAccessTokenAsync, pause)
    );
    try
    {
      Link.Restore();
      Uploads.Restore();
    }
    catch (Exception exception)
    {
      // Uploading starts from scratch then; recording and replays do not depend on it.
      Main.Instance?.LogException("YouTube/Restore", exception);
    }
    _refresh = new StoredDataRefresh(Link, youTube, pause);
    _refresh.Start();
  }

  /// <summary>An upload that is still running stops here and can be continued after the next start.</summary>
  public void Disable()
  {
    _refresh?.Dispose();
    Uploads?.Dispose();
    Link?.Dispose();
    if (_http?.IsValueCreated == true)
      _http.Value.Dispose();
    _http = null;
  }

  internal YouTubeLinkSnapshot StartLink()
  {
    // The parts of one video cannot go to two channels.
    if (Uploads.IsRunning)
      throw new YouTubeException(YouTubeErrors.UploadBusy, "Wait for the upload before changing the channel.");
    return Link.Start();
  }

  internal YouTubeLinkSnapshot Unlink()
  {
    Uploads.Forget();
    return Link.Unlink();
  }

  // Requests bring their own time limits, since a large video takes as long as it takes. YouTube's
  // "308 Resume Incomplete" is an answer, not a redirect.
  internal static HttpClient CreateHttpClient(HttpMessageHandler handler = null)
  {
    var http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
    {
      Timeout = Timeout.InfiniteTimeSpan,
    };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("TUFReplay-YouTube/1.0");
    http.DefaultRequestHeaders.ExpectContinue = false;
    return http;
  }

  private static void OpenBrowser(string address) => UnityMainThread.Post(() => Application.OpenURL(address));
}
