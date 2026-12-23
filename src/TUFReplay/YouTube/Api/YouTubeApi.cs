using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TUFReplay.YouTube.Models;

namespace TUFReplay.YouTube.Api;

/// <summary>A video on YouTube, as YouTube describes it.</summary>
internal sealed class UploadedVideo
{
  public string Id;
  public string Title;
  public string Privacy;
  public string ChannelId;
  public string ChannelTitle;
}

/// <summary>Where an upload stands according to YouTube: finished, or the first byte it still needs.</summary>
internal sealed class UploadProgress
{
  public UploadedVideo Video;
  public long NextByte;
}

/// <summary>One range of the file to send, and what watches it on the way.</summary>
internal sealed class UploadRange
{
  public FileStream File;
  public long Offset;
  public long Length;
  public long Total;
  public string ContentType;

  /// <summary>Called after each piece with its size.</summary>
  public Action<int> Sent;

  /// <summary>Asked between pieces; true stops the request with <see cref="UploadPausedException"/>.</summary>
  public Func<bool> ShouldPause;
}

/// <summary>The range was stopped on purpose, so that the game has the computer to itself.</summary>
internal sealed class UploadPausedException : Exception { }

internal interface IYouTubeApi
{
  /// <summary>The channel this access is for, or null when the account has none.</summary>
  Task<YouTubeChannelRecord> GetOwnChannelAsync(string accessToken, CancellationToken cancellation);

  /// <summary>Tells YouTube about the video and returns the address that takes its bytes.</summary>
  Task<Uri> StartUploadAsync(
    string accessToken,
    VideoDetails details,
    long size,
    string contentType,
    CancellationToken cancellation
  );

  Task<UploadProgress> ReadUploadAsync(string accessToken, Uri session, long size, CancellationToken cancellation);

  Task<UploadProgress> SendAsync(string accessToken, Uri session, UploadRange range, CancellationToken cancellation);

  /// <summary>Gives a video on the channel its picture.</summary>
  Task SetThumbnailAsync(string accessToken, string videoId, VideoThumbnail thumbnail, CancellationToken cancellation);

  /// <summary>
  /// What YouTube says about up to <see cref="YouTubeApi.VideosAtOnce"/> videos now. It leaves out the
  /// ones it no longer has, and other channels' private ones.
  /// </summary>
  Task<IReadOnlyList<UploadedVideo>> ReadVideosAsync(
    string accessToken,
    IEnumerable<string> videoIds,
    CancellationToken cancellation
  );
}

// https://developers.google.com/youtube/v3/guides/using_resumable_upload_protocol
internal sealed class YouTubeApi : IYouTubeApi
{
  // Both questions name every field they want, as the privacy policy says. YouTube leaves out the rest.
  private const string ChannelUrl =
    "https://www.googleapis.com/youtube/v3/channels?part=snippet&mine=true"
    + "&fields=items(id,snippet(title,customUrl,thumbnails(default(url),medium(url))))";
  private const string VideosUrl =
    "https://www.googleapis.com/youtube/v3/videos?part=snippet,status"
    + "&fields=kind,items(id,snippet(title,channelId,channelTitle),status(privacyStatus))&id=";
  private const string VideosKind = "youtube#videoListResponse";

  /// <summary>YouTube's limit for one question, which costs the same for one video as for fifty.</summary>
  public const int VideosAtOnce = 50;

  private const string UploadUrl =
    "https://www.googleapis.com/upload/youtube/v3/videos?uploadType=resumable&part=snippet,status";
  private const string ThumbnailUrl =
    "https://www.googleapis.com/upload/youtube/v3/thumbnails/set?uploadType=media&videoId=";
  private const int ResumeIncomplete = 308;
  private const int PieceBytes = 128 * 1024;
  private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(60);

  private readonly Lazy<HttpClient> _http;

  // One upload runs at a time, so its pieces can share this buffer.
  private readonly byte[] _piece = new byte[PieceBytes];

  public YouTubeApi(Lazy<HttpClient> http) => _http = http;

  public async Task<YouTubeChannelRecord> GetOwnChannelAsync(string accessToken, CancellationToken cancellation)
  {
    using CancellationTokenSource timeout = Limit(cancellation);
    using HttpRequestMessage request = Request(HttpMethod.Get, new Uri(ChannelUrl), accessToken);
    using HttpResponseMessage response = await _http.Value.SendAsync(request, timeout.Token).ConfigureAwait(false);
    JObject body = await HttpJson.ReadObjectAsync(response, timeout.Token).ConfigureAwait(false);
    if (!response.IsSuccessStatusCode)
      throw YouTubeApiException.From((int)response.StatusCode, body);
    if (!(body?["items"] is JArray items) || items.Count == 0)
      return null;
    JToken snippet = (items[0] as JObject)?["snippet"];
    return new YouTubeChannelRecord
    {
      Id = HttpJson.Text(items[0], "id"),
      Title = HttpJson.Text(snippet, "title"),
      Handle = HttpJson.Text(snippet, "customUrl"),
      AvatarUrl = ReadAvatar((snippet as JObject)?["thumbnails"] as JObject),
    };
  }

  public async Task<Uri> StartUploadAsync(
    string accessToken,
    VideoDetails details,
    long size,
    string contentType,
    CancellationToken cancellation
  )
  {
    using CancellationTokenSource timeout = Limit(cancellation);
    using HttpRequestMessage request = Request(HttpMethod.Post, new Uri(UploadUrl), accessToken);
    request.Headers.Add("X-Upload-Content-Length", size.ToString(System.Globalization.CultureInfo.InvariantCulture));
    request.Headers.Add("X-Upload-Content-Type", contentType);
    request.Content = new StringContent(VideoJson(details), Encoding.UTF8, "application/json");
    using HttpResponseMessage response = await _http.Value.SendAsync(request, timeout.Token).ConfigureAwait(false);
    if (!response.IsSuccessStatusCode)
      throw YouTubeApiException.From(
        (int)response.StatusCode,
        await HttpJson.ReadObjectAsync(response, timeout.Token).ConfigureAwait(false)
      );
    Uri session = response.Headers.Location;
    if (!IsGoogleAddress(session))
      throw new HttpRequestException("YouTube did not say where to send the video.");
    return session;
  }

  public async Task<UploadProgress> ReadUploadAsync(
    string accessToken,
    Uri session,
    long size,
    CancellationToken cancellation
  )
  {
    using CancellationTokenSource timeout = Limit(cancellation);
    using HttpRequestMessage request = Request(HttpMethod.Put, session, accessToken);
    request.Content = new ByteArrayContent(Array.Empty<byte>());
    request.Content.Headers.ContentRange = new ContentRangeHeaderValue(size);
    using HttpResponseMessage response = await _http.Value.SendAsync(request, timeout.Token).ConfigureAwait(false);
    return await ReadProgressAsync(response, timeout.Token).ConfigureAwait(false);
  }

  public async Task<UploadProgress> SendAsync(
    string accessToken,
    Uri session,
    UploadRange range,
    CancellationToken cancellation
  )
  {
    // Every piece that gets through starts the limit again, so only a connection that stopped
    // moving runs into it, however long the whole range takes.
    using CancellationTokenSource timeout = Limit(cancellation);
    bool paused = false;
    void Sent(int count)
    {
      timeout.CancelAfter(AnswerTimeout);
      range.Sent(count);
      if (!range.ShouldPause())
        return;
      paused = true;
      timeout.Cancel();
      throw new UploadPausedException();
    }

    using HttpRequestMessage request = Request(HttpMethod.Put, session, accessToken);
    request.Content = new FileRangeContent(
      range.File,
      range.Offset,
      range.Length,
      range.Total,
      range.ContentType,
      _piece,
      Sent
    );
    try
    {
      using HttpResponseMessage response = await _http
        .Value.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
        .ConfigureAwait(false);
      return await ReadProgressAsync(response, timeout.Token).ConfigureAwait(false);
    }
    catch (Exception) when (paused)
    {
      // Which exception a stopped request ends with differs between .NET and Unity's Mono.
      throw new UploadPausedException();
    }
    catch (Exception exception) when (LocalFailure(exception) is YouTubeException local)
    {
      throw local;
    }
  }

  public async Task SetThumbnailAsync(
    string accessToken,
    string videoId,
    VideoThumbnail thumbnail,
    CancellationToken cancellation
  )
  {
    using CancellationTokenSource timeout = Limit(cancellation);
    using HttpRequestMessage request = Request(
      HttpMethod.Post,
      new Uri(ThumbnailUrl + Uri.EscapeDataString(videoId)),
      accessToken
    );
    request.Content = new ByteArrayContent(thumbnail.Image);
    request.Content.Headers.ContentType = new MediaTypeHeaderValue(thumbnail.ContentType);
    using HttpResponseMessage response = await _http.Value.SendAsync(request, timeout.Token).ConfigureAwait(false);
    if (!response.IsSuccessStatusCode)
      throw YouTubeApiException.From(
        (int)response.StatusCode,
        await HttpJson.ReadObjectAsync(response, timeout.Token).ConfigureAwait(false)
      );
  }

  public async Task<IReadOnlyList<UploadedVideo>> ReadVideosAsync(
    string accessToken,
    IEnumerable<string> videoIds,
    CancellationToken cancellation
  )
  {
    using CancellationTokenSource timeout = Limit(cancellation);
    using HttpRequestMessage request = Request(
      HttpMethod.Get,
      new Uri(VideosUrl + string.Join(",", videoIds.Select(Uri.EscapeDataString))),
      accessToken
    );
    using HttpResponseMessage response = await _http.Value.SendAsync(request, timeout.Token).ConfigureAwait(false);
    JObject body = await HttpJson.ReadObjectAsync(response, timeout.Token).ConfigureAwait(false);
    if (!response.IsSuccessStatusCode)
      throw YouTubeApiException.From((int)response.StatusCode, body);
    // Google leaves out a list that is empty. A video that is not in it counts as deleted, so the
    // answer has to say that it is one about videos.
    if (HttpJson.Text(body, "kind") != VideosKind)
      throw new HttpRequestException("YouTube's answer about videos was not readable.");
    return (body["items"] as JArray ?? new JArray())
      .Select(ReadVideo)
      .Where(video => !string.IsNullOrEmpty(video.Id))
      .ToArray();
  }

  // HttpClient can wrap what the request body threw.
  private static YouTubeException LocalFailure(Exception exception)
  {
    for (Exception cause = exception; cause != null; cause = cause.InnerException)
      if (cause is YouTubeException local)
        return local;
    return null;
  }

  private static async Task<UploadProgress> ReadProgressAsync(
    HttpResponseMessage response,
    CancellationToken cancellation
  )
  {
    if ((int)response.StatusCode == ResumeIncomplete)
      return new UploadProgress { NextByte = ReadNextByte(response) };
    JObject body = await HttpJson.ReadObjectAsync(response, cancellation).ConfigureAwait(false);
    if (!response.IsSuccessStatusCode)
      throw YouTubeApiException.From((int)response.StatusCode, body);
    UploadedVideo video = ReadVideo(body);
    if (string.IsNullOrEmpty(video.Id))
      // The video exists; asking again brings the same answer.
      throw new HttpRequestException("YouTube's answer to the finished upload was not readable.");
    return new UploadProgress { Video = video };
  }

  private static UploadedVideo ReadVideo(JToken body)
  {
    var video = body as JObject;
    JToken snippet = video?["snippet"];
    return new UploadedVideo
    {
      Id = HttpJson.Text(video, "id"),
      Title = HttpJson.Text(snippet, "title"),
      ChannelId = HttpJson.Text(snippet, "channelId"),
      ChannelTitle = HttpJson.Text(snippet, "channelTitle"),
      Privacy = HttpJson.Text(video?["status"], "privacyStatus"),
    };
  }

  // "Range: bytes=0-999999" means the first million bytes arrived. No header: nothing did.
  private static long ReadNextByte(HttpResponseMessage response)
  {
    if (!response.Headers.TryGetValues("Range", out IEnumerable<string> values))
      return 0;
    string range = values.FirstOrDefault() ?? "";
    int separator = range.LastIndexOf('-');
    if (separator >= 0 && long.TryParse(range.Substring(separator + 1), out long last) && last >= 0)
      return last + 1;
    throw new HttpRequestException("YouTube's upload progress was not readable: " + range);
  }

  // Exactly what the person confirmed: nothing is trimmed, added or replaced here.
  internal static string VideoJson(VideoDetails details)
  {
    var snippet = new JObject
    {
      ["title"] = details.Title,
      ["description"] = details.Description,
      ["categoryId"] = details.CategoryId,
    };
    if (details.Tags?.Length > 0)
      snippet["tags"] = new JArray(details.Tags.Cast<object>().ToArray());
    return new JObject
    {
      ["snippet"] = snippet,
      ["status"] = new JObject
      {
        ["privacyStatus"] = details.Privacy,
        ["selfDeclaredMadeForKids"] = details.MadeForKids,
      },
    }.ToString(Formatting.None);
  }

  private static string ReadAvatar(JObject thumbnails) =>
    HttpJson.Text(thumbnails?["default"], "url") ?? HttpJson.Text(thumbnails?["medium"], "url");

  // The access token goes along with every piece, so it only goes to Google.
  private static bool IsGoogleAddress(Uri address) =>
    address != null
    && address.IsAbsoluteUri
    && address.Scheme == Uri.UriSchemeHttps
    && address.Host.EndsWith(".googleapis.com", StringComparison.OrdinalIgnoreCase);

  private static HttpRequestMessage Request(HttpMethod method, Uri address, string accessToken)
  {
    var request = new HttpRequestMessage(method, address);
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
    return request;
  }

  private static CancellationTokenSource Limit(CancellationToken cancellation)
  {
    var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
    timeout.CancelAfter(AnswerTimeout);
    return timeout;
  }
}
