using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using TUFReplay.YouTube;
using TUFReplay.YouTube.Auth;

/// <summary>
/// Google's sign-in and YouTube's resumable upload in memory, as far as TUFReplay uses them. Like the
/// real one, it keeps only whole 256 KiB blocks of a request that broke off.
/// </summary>
internal sealed class FakeYouTube : HttpMessageHandler
{
  public const string ClientId = "test-client.apps.googleusercontent.com";
  public const string ClientSecret = "test-client-secret";
  public const int Block = 256 * 1024;

  private readonly object _gate = new();
  private MemoryStream _received = new();
  private int _sessions;
  private long _size;

  public readonly List<string> Log = new();
  public readonly List<string> Revoked = new();

  /// <summary>Taken one by one by upload requests, before the normal answer. Null means the normal one.</summary>
  public readonly Queue<Func<HttpRequestMessage, Task<HttpResponseMessage>>> NextUploadAnswers = new();

  /// <summary>The same for thumbnails.</summary>
  public readonly Queue<Func<HttpRequestMessage, Task<HttpResponseMessage>>> NextThumbnailAnswers = new();
  public byte[] Thumbnail;

  /// <summary>The same for questions about videos.</summary>
  public readonly Queue<Func<HttpRequestMessage, Task<HttpResponseMessage>>> NextVideoAnswers = new();

  /// <summary>What it has by video ID. A private one only shows to its own channel.</summary>
  public readonly Dictionary<string, FakeVideo> Videos = new();

  public bool Offline;
  public bool AccessLost;
  public bool HasChannel = true;
  public int ChannelReads;
  public string ChannelId = "UC-test";
  public string ChannelTitle = "Guhyeon <ADOFAI>";
  public string GrantedScopes = YouTubeOAuthClient.UploadScope + " " + YouTubeOAuthClient.ChannelScope;
  public string RefreshedScopes;
  public string RefreshToken = "refresh-secret";
  public string ExpectedChallenge;
  public string AppliedPrivacy;
  public int Refreshes;
  public JObject Metadata;

  public byte[] Received
  {
    get
    {
      lock (_gate)
        return _received.ToArray();
    }
  }

  public int Sessions => _sessions;

  public Lazy<HttpClient> CreateClient() => new(() => YouTubeFeature.CreateHttpClient(this));

  protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
  {
    await Task.Yield();
    token.ThrowIfCancellationRequested();
    if (Offline)
      throw new HttpRequestException("No route to host.");
    string path = request.RequestUri.AbsolutePath;
    if (path == "/token")
      return Token(Form(await request.Content.ReadAsStringAsync(token)));
    if (path == "/revoke")
      return Revoke(Form(await request.Content.ReadAsStringAsync(token))["token"]);
    TestFixture.Assert(
      request.Headers.Authorization?.Scheme == "Bearer"
        && request.Headers.Authorization.Parameter.StartsWith("access-"),
      "A YouTube request came without the access token."
    );
    if (path == "/youtube/v3/channels")
      return Refusal() ?? Channels(Form(request.RequestUri.Query.TrimStart('?')));
    if (path == "/youtube/v3/videos")
      return await ReadVideosAsync(request);
    if (path == "/upload/youtube/v3/thumbnails/set")
      return await SetThumbnailAsync(request);
    return await UploadAsync(request);
  }

  private HttpResponseMessage Token(Dictionary<string, string> form)
  {
    TestFixture.Assert(form["client_id"] == ClientId, "A token request did not name the client.");
    // Like the real one, which wants it from desktop apps too.
    if (!form.TryGetValue("client_secret", out string secret) || secret != ClientSecret)
      return Json(HttpStatusCode.BadRequest, new JObject { ["error"] = "invalid_request" });
    var tokens = new JObject { ["expires_in"] = 3599, ["token_type"] = "Bearer" };
    if (form["grant_type"] == "authorization_code")
    {
      string challenge = Convert
        .ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"])))
        .TrimEnd('=')
        .Replace('+', '-')
        .Replace('/', '_');
      if (form["code"] != "4/code+with/signs" || challenge != ExpectedChallenge)
        return Json(HttpStatusCode.BadRequest, new JObject { ["error"] = "invalid_grant" });
      Log.Add("exchange");
      tokens["refresh_token"] = RefreshToken;
      tokens["scope"] = GrantedScopes;
    }
    else
    {
      if (AccessLost || form["refresh_token"] != RefreshToken)
        return Json(
          HttpStatusCode.BadRequest,
          new JObject { ["error"] = "invalid_grant", ["error_description"] = "Token has been expired or revoked." }
        );
      Interlocked.Increment(ref Refreshes);
      if (RefreshedScopes != null)
        tokens["scope"] = RefreshedScopes;
      Log.Add("refresh");
    }
    tokens["access_token"] = "access-" + Refreshes;
    return Json(HttpStatusCode.OK, tokens);
  }

  private HttpResponseMessage Revoke(string token)
  {
    Revoked.Add(token);
    return AccessLost
      ? Json(HttpStatusCode.BadRequest, new JObject { ["error"] = "invalid_token" })
      : Json(HttpStatusCode.OK, new JObject());
  }

  // What both questions about the channel answer without the permission to read it.
  private HttpResponseMessage Refusal() =>
    AccessLost ? Refuse(401, "authError")(null).Result
    : !GrantedScopes.Contains(YouTubeOAuthClient.ChannelScope) ? Refuse(403, "insufficientPermissions")(null).Result
    : null;

  private HttpResponseMessage Channels(Dictionary<string, string> query)
  {
    Interlocked.Increment(ref ChannelReads);
    TestFixture.Assert(
      query["fields"] == "items(id,snippet(title,customUrl,thumbnails(default(url),medium(url))))",
      "More was asked about the channel than the privacy policy says: " + query["fields"]
    );
    return Json(
      HttpStatusCode.OK,
      new JObject
      {
        ["items"] = HasChannel
          ? new JArray(
            new JObject
            {
              ["id"] = ChannelId,
              ["snippet"] = new JObject
              {
                ["title"] = ChannelTitle,
                ["customUrl"] = "@guhyeon",
                ["thumbnails"] = new JObject { ["default"] = new JObject { ["url"] = "https://yt3.ggpht.com/avatar" } },
              },
            }
          )
          : new JArray(),
      }
    );
  }

  private async Task<HttpResponseMessage> ReadVideosAsync(HttpRequestMessage request)
  {
    Dictionary<string, string> query = Form(request.RequestUri.Query.TrimStart('?'));
    string[] ids = query["id"].Split(',');
    lock (_gate)
      Log.Add("videos " + ids.Length);
    TestFixture.Assert(
      query["part"] == "snippet,status" && ids.Length <= 50 && ids.Distinct().Count() == ids.Length,
      "YouTube was asked wrongly: " + request.RequestUri
    );
    if (NextVideoAnswers.TryDequeue(out var answer) && answer != null)
      return await answer(request);
    HttpResponseMessage refusal = Refusal();
    if (refusal != null)
      return refusal;
    var found = new JArray(
      from id in ids
      where Videos.TryGetValue(id, out FakeVideo video) && (video.Privacy != "private" || video.ChannelId == ChannelId)
      select Videos[id].ToJson(id)
    );
    var body = new JObject { ["kind"] = "youtube#videoListResponse" };
    // Google leaves out an empty list when an answer is asked for by its fields.
    if (found.Count > 0)
      body["items"] = found;
    return Json(HttpStatusCode.OK, body);
  }

  private async Task<HttpResponseMessage> SetThumbnailAsync(HttpRequestMessage request)
  {
    lock (_gate)
      Log.Add("thumbnail");
    if (NextThumbnailAnswers.TryDequeue(out var answer) && answer != null)
      return await answer(request);
    TestFixture.Assert(
      request.Method == HttpMethod.Post
        && request.RequestUri.Query == "?uploadType=media&videoId=video-" + _sessions
        && request.Content.Headers.ContentType.MediaType == "image/jpeg",
      "The thumbnail was sent wrongly: " + request.RequestUri + ", " + request.Content.Headers.ContentType
    );
    Thumbnail = await request.Content.ReadAsByteArrayAsync();
    return Json(HttpStatusCode.OK, new JObject { ["kind"] = "youtube#thumbnailSetResponse" });
  }

  private async Task<HttpResponseMessage> UploadAsync(HttpRequestMessage request)
  {
    Func<HttpRequestMessage, Task<HttpResponseMessage>> answer = null;
    lock (_gate)
      if (NextUploadAnswers.Count > 0)
        answer = NextUploadAnswers.Dequeue();
    if (answer != null)
      return await answer(request);

    if (request.Method == HttpMethod.Post)
    {
      Metadata = JObject.Parse(await request.Content.ReadAsStringAsync());
      TestFixture.Assert(
        request.RequestUri.Query == "?uploadType=resumable&part=snippet,status",
        "The upload was not started as a resumable one."
      );
      TestFixture.Assert(
        request.Headers.GetValues("X-Upload-Content-Type").Single() == "video/mp4",
        "YouTube was not told the video's type."
      );
      lock (_gate)
      {
        _size = long.Parse(request.Headers.GetValues("X-Upload-Content-Length").Single());
        _received = new MemoryStream();
        _sessions++;
        Log.Add("start");
      }
      var started = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Array.Empty<byte>()) };
      started.Headers.Location = Session(_sessions);
      return started;
    }

    TestFixture.Assert(request.RequestUri == Session(_sessions), "Bytes went to an address YouTube did not give.");
    ContentRangeHeaderValue range = request.Content.Headers.ContentRange;
    TestFixture.Assert(range.Length == _size, "A request named the wrong size.");
    if (!range.HasRange)
    {
      lock (_gate)
        Log.Add("ask");
      return Progress();
    }
    lock (_gate)
      Log.Add("send " + range.From + "-" + range.To);
    TestFixture.Assert(range.From == Received.Length, "Bytes were skipped or sent twice.");
    byte[] body = await request.Content.ReadAsByteArrayAsync();
    TestFixture.Assert(body.Length == range.To - range.From + 1, "A range did not have the size it named.");
    TestFixture.Assert(
      body.Length % Block == 0 || range.To == _size - 1,
      "Only the last range may break YouTube's block size."
    );
    lock (_gate)
      _received.Write(body);
    return Progress();
  }

  private HttpResponseMessage Progress()
  {
    lock (_gate)
    {
      if (_received.Length == _size)
        return Finished();
      var response = new HttpResponseMessage((HttpStatusCode)308)
      {
        Content = new ByteArrayContent(Array.Empty<byte>()),
      };
      if (_received.Length > 0)
        response.Headers.TryAddWithoutValidation("Range", "bytes=0-" + (_received.Length - 1));
      return response;
    }
  }

  private HttpResponseMessage Finished() =>
    Json(
      HttpStatusCode.Created,
      new JObject
      {
        ["id"] = "video-" + _sessions,
        ["snippet"] = new JObject
        {
          ["title"] = Metadata["snippet"]["title"],
          ["channelId"] = ChannelId,
          ["channelTitle"] = ChannelTitle,
        },
        ["status"] = new JObject
        {
          ["uploadStatus"] = "uploaded",
          ["privacyStatus"] = AppliedPrivacy ?? Metadata["status"]["privacyStatus"],
        },
      }
    );

  /// <summary>Takes some of a range, or all of it, and then loses the connection.</summary>
  public Func<HttpRequestMessage, Task<HttpResponseMessage>> DropAfter(
    int bytes,
    Action before = null,
    Action after = null
  ) =>
    async request =>
    {
      before?.Invoke();
      var taken = new BreakingStream(bytes);
      try
      {
        await request.Content.CopyToAsync(taken);
      }
      finally
      {
        lock (_gate)
          _received.Write(taken.Bytes, 0, taken.Bytes.Length / Block * Block);
        after?.Invoke();
      }
      throw new HttpRequestException("The connection was closed.");
    };

  public static Func<HttpRequestMessage, Task<HttpResponseMessage>> Refuse(
    int status,
    string reason,
    string message = "Refused.",
    string quotaUnit = null
  ) =>
    _ =>
      Task.FromResult(
        Json(
          (HttpStatusCode)status,
          new JObject
          {
            ["error"] = new JObject
            {
              ["code"] = status,
              ["message"] = message,
              ["errors"] = new JArray(new JObject { ["reason"] = reason, ["domain"] = "youtube" }),
              ["details"] =
                quotaUnit == null
                  ? new JArray()
                  : new JArray(new JObject { ["metadata"] = new JObject { ["quota_unit"] = quotaUnit } }),
            },
          }
        )
      );

  private static Uri Session(int number) =>
    new("https://www.googleapis.com/upload/youtube/v3/videos?uploadType=resumable&upload_id=session-" + number);

  /// <summary>What YouTube says about a session it no longer has: plain text, unlike its other errors.</summary>
  public static Task<HttpResponseMessage> SessionGone(HttpRequestMessage request) =>
    Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("Not Found") });

  private static HttpResponseMessage Json(HttpStatusCode status, JObject body) =>
    new(status) { Content = new StringContent(body.ToString(), Encoding.UTF8, "application/json") };

  private static Dictionary<string, string> Form(string body) =>
    body.Split('&')
      .Select(pair => pair.Split('=', 2))
      .ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1].Replace('+', ' ')));

  internal sealed record FakeVideo(string Title, string Privacy, string ChannelId, string ChannelTitle)
  {
    public JObject ToJson(string id) =>
      new()
      {
        ["id"] = id,
        ["snippet"] = new JObject
        {
          ["title"] = Title,
          ["channelId"] = ChannelId,
          ["channelTitle"] = ChannelTitle,
        },
        ["status"] = new JObject { ["privacyStatus"] = Privacy },
      };
  }

  private sealed class BreakingStream : MemoryStream
  {
    private readonly int _limit;

    public BreakingStream(int limit) => _limit = limit;

    public byte[] Bytes => ToArray();

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token)
    {
      int room = Math.Min(count, _limit - (int)Length);
      base.Write(buffer, offset, room);
      return room < count ? throw new IOException("Broken pipe.") : Task.CompletedTask;
    }
  }
}
