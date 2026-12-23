using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TUFReplay.YouTube;
using TUFReplay.YouTube.Api;
using TUFReplay.YouTube.Auth;
using TUFReplay.YouTube.Models;
using TUFReplay.YouTube.Uploads;

// Runs the built sign-in listener and uploader on Mono with real sockets, without loading the game.
// Mono's HTTP client differs from the .NET one the C# tests use: it must not follow YouTube's 308 as
// a redirect, must stream a range instead of collecting it in memory, and must let go of a request
// that is paused, cancelled or cut off. Built as TUFReplay.Tests to reach the mod's internal types.
internal static class YouTubeUploadMono
{
  private const int Block = 256 * 1024;

  private static int Main(string[] args)
  {
    try
    {
      Console.WriteLine("HTTP client: " + typeof(HttpClient).Assembly.Location);
      string folder = args[0];
      SignInListenerAnswersTheBrowser().GetAwaiter().GetResult();
      UploadContinuesAfterLostConnections(folder).GetAwaiter().GetResult();
      UploadStandsBackWhilePlaying(folder).GetAwaiter().GetResult();
      UploadStreamsAndCancels(folder).GetAwaiter().GetResult();
      return 0;
    }
    catch (Exception error)
    {
      Console.Error.WriteLine(error);
      return 1;
    }
  }

  private static async Task SignInListenerAnswersTheBrowser()
  {
    using (var listener = new LoopbackCallbackListener())
    using (var http = new HttpClient())
    using (var silent = new TcpClient())
    {
      var address = new Uri(listener.Address);
      await silent.ConnectAsync(address.Host, address.Port);
      Task<BrowserRequest> waiting = listener.WaitAsync("expected", CancellationToken.None);
      HttpResponseMessage stranger = await http.GetAsync(listener.Address + "/?state=other&code=1");
      Require(stranger.StatusCode == HttpStatusCode.NotFound, "a stranger's request was answered");
      Task<string> page = http.GetStringAsync(listener.Address + "/?state=expected&code=4%2Fabc");
      using (BrowserRequest callback = await waiting)
      {
        Require(callback.Code == "4/abc", "the code was not read");
        await callback.ShowAsync(SignInPage.Linked("채널", true));
      }
      // Mono writes Korean as numeric entities, which look the same in a browser.
      string shown = WebUtility.HtmlDecode(await page);
      Require(shown.Contains("채널을 연결했어요") && !shown.Contains("{{"), "the browser got another page: " + shown);
    }
    using (var cancel = new CancellationTokenSource(100))
    using (var listener = new LoopbackCallbackListener())
    {
      bool cancelled = false;
      try
      {
        await listener.WaitAsync("expected", cancel.Token);
      }
      catch (OperationCanceledException)
      {
        cancelled = true;
      }
      Require(cancelled, "a cancelled sign-in kept waiting");
    }
    Console.WriteLine("PASS the sign-in listener answers the browser");
  }

  private static async Task UploadContinuesAfterLostConnections(string folder)
  {
    using (var run = new Run(folder, 11 * Block + 777))
    {
      // Request 1 opens the session. The second one breaks off in the middle of its range.
      run.Server.CutAfter[2] = 2 * Block + 100;
      run.Server.CutAfter[5] = 0;
      UploadedVideo video = await run.Upload(CancellationToken.None);
      Require(video.Id == "mono-video", "the finished video was not read");
      Require(run.Server.Received.ToArray().SequenceEqual(run.Bytes), "the video did not arrive as it was");
      Require(run.Server.Sessions == 1, "the upload started over: " + run.Server.Sessions);
      Require(run.States.Contains("waiting"), "a lost connection was not noticed");
      Require(run.Server.Asked >= 2, "YouTube was not asked where to continue");

      byte[] picture = Enumerable.Range(0, 300000).Select(index => (byte)index).ToArray();
      new byte[] { 0xFF, 0xD8, 0xFF }.CopyTo(picture, 0);
      await run.SetThumbnail(video.Id, VideoThumbnail.Read(picture));
      Require(run.Server.Thumbnail.ToArray().SequenceEqual(picture), "the thumbnail did not arrive as it was");
    }
    Console.WriteLine("PASS 308 answers and lost connections continue the upload, and its thumbnail follows");
  }

  private static async Task UploadStandsBackWhilePlaying(string folder)
  {
    using (var run = new Run(folder, 12 * Block))
    {
      run.PauseAt = 5 * Block;
      UploadedVideo video = await run.Upload(CancellationToken.None);
      Require(run.Paused, "the upload did not stand back");
      Require(video.Id == "mono-video", "the upload did not go on afterwards");
      Require(run.Server.Received.ToArray().SequenceEqual(run.Bytes), "the video did not arrive as it was");
      Require(!run.States.Contains("waiting"), "standing back was taken for a lost connection");
    }
    Console.WriteLine("PASS a pause stops a running request and continues after it");
  }

  private static async Task UploadStreamsAndCancels(string folder)
  {
    using (var run = new Run(folder, 160 * Block, 160 * Block))
    using (var cancel = new CancellationTokenSource())
    {
      run.Server.StopReadingAfter = Block;
      Task<UploadedVideo> upload = run.Upload(cancel.Token);
      await Task.Delay(2500);
      Require(run.Sent > 0, "nothing was sent");
      Require(run.Sent < run.Bytes.Length / 2, "the range was collected in memory: " + run.Sent);
      var clock = Stopwatch.StartNew();
      cancel.Cancel();
      bool ended = await Task.WhenAny(upload, Task.Delay(10000)) == upload;
      Require(ended && upload.Status != TaskStatus.RanToCompletion, "cancelling did not stop the request");
      _ = upload.Exception;
      Require(clock.ElapsedMilliseconds < 5000, "cancelling took " + clock.ElapsedMilliseconds + " ms");
    }
    Console.WriteLine("PASS a range streams from the disk and stops when it is cancelled");
  }

  private static void Require(bool condition, string message)
  {
    if (!condition)
      throw new Exception(message);
  }

  private sealed class Run : IUploadObserver, IUploadPause, IDisposable
  {
    private readonly long _rangeBytes;
    private readonly VideoFile _file;
    private readonly HttpClient _http;
    public readonly Server Server = new Server();
    public readonly byte[] Bytes;
    public readonly List<string> States = new List<string>();
    public long PauseAt = long.MaxValue;
    public bool Paused;
    public long Sent;

    public Run(string folder, int size, long rangeBytes = 4 * Block)
    {
      _rangeBytes = rangeBytes;
      Bytes = new byte[size];
      new Random(size).NextBytes(Bytes);
      string path = Path.Combine(folder, size + ".mp4");
      File.WriteAllBytes(path, Bytes);
      _file = VideoFile.Read(path);
      // The mod's own handler, with the connection led to the local server.
      _http = YouTubeFeature.CreateHttpClient(
        new ToLocalServer(Server.Port, new HttpClientHandler { AllowAutoRedirect = false })
      );
    }

    public Task<UploadedVideo> Upload(CancellationToken cancellation) =>
      new ResumableUpload(
        new YouTubeApi(new Lazy<HttpClient>(() => _http)),
        (renew, token) => Task.FromResult("access"),
        this,
        (delay, token) => Task.Delay(20, token),
        _rangeBytes
      ).RunAsync(
        _file,
        new VideoDetails
        {
          Title = "제목",
          Description = "",
          Tags = new string[0],
          CategoryId = "20",
          Privacy = "private",
        },
        null,
        this,
        cancellation
      );

    public Task SetThumbnail(string videoId, VideoThumbnail thumbnail) =>
      new ThumbnailUpload(
        new YouTubeApi(new Lazy<HttpClient>(() => _http)),
        (renew, token) => Task.FromResult("access"),
        this
      ).RunAsync(videoId, thumbnail, OnState, CancellationToken.None);

    public void OnState(string state) => States.Add(state);

    public void OnSession(Uri session) { }

    public void OnProgress(long bytes) => Interlocked.Exchange(ref Sent, bytes);

    public bool IsPaused => !Paused && Interlocked.Read(ref Sent) >= PauseAt;

    public async Task WaitAsync(CancellationToken cancellation)
    {
      await Task.Delay(100, cancellation);
      Paused = true;
    }

    public void Dispose()
    {
      _http.Dispose();
      Server.Dispose();
    }
  }

  private sealed class ToLocalServer : DelegatingHandler
  {
    private readonly int _port;

    public ToLocalServer(int port, HttpMessageHandler inner)
      : base(inner) => _port = port;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
      request.RequestUri = new Uri("http://127.0.0.1:" + _port + request.RequestUri.PathAndQuery);
      return base.SendAsync(request, token);
    }
  }

  // YouTube's side of the protocol on a bare socket, to break connections at an exact byte.
  private sealed class Server : IDisposable
  {
    private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
    private int _requests;
    private long _size;
    public readonly Dictionary<int, int> CutAfter = new Dictionary<int, int>();
    public readonly MemoryStream Received = new MemoryStream();
    public readonly MemoryStream Thumbnail = new MemoryStream();
    public int StopReadingAfter = int.MaxValue;
    public int Sessions;
    public int Asked;

    public Server()
    {
      _listener.Start();
      Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
      _ = AcceptAsync();
    }

    public int Port { get; }

    private async Task AcceptAsync()
    {
      while (true)
      {
        TcpClient client;
        try
        {
          client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
        }
        catch
        {
          return;
        }
        _ = Task.Run(() => Serve(client));
      }
    }

    private void Serve(TcpClient client)
    {
      using (client)
      {
        NetworkStream stream = client.GetStream();
        try
        {
          while (Answer(stream)) { }
        }
        catch (IOException) { }
      }
    }

    private bool Answer(Stream stream)
    {
      string head = ReadHead(stream);
      if (head == null)
        return false;
      int request = Interlocked.Increment(ref _requests);
      long length = long.Parse(Header(head, "Content-Length") ?? "0");
      if (Header(head, "Expect") != null)
        throw new Exception("the request waited for a 100-continue");
      if (head.StartsWith("POST /upload/youtube/v3/thumbnails/set?uploadType=media&videoId=mono-video "))
      {
        ReadBody(stream, length, Thumbnail, int.MaxValue);
        Write(stream, "200 OK", "", "{}");
        return true;
      }
      if (head.StartsWith("POST "))
      {
        ReadBody(stream, length, null, int.MaxValue);
        _size = long.Parse(Header(head, "X-Upload-Content-Length"));
        Sessions++;
        Write(stream, "200 OK", "Location: https://www.googleapis.com/upload/youtube/v3/videos?upload_id=1\r\n", "");
        return true;
      }
      string range = Header(head, "Content-Range");
      if (range == "bytes */" + _size)
        Asked++;
      else
      {
        if (!range.StartsWith("bytes " + Received.Length + "-") || !range.EndsWith("/" + _size))
          throw new Exception("unexpected range: " + range);
        int cut;
        if (!CutAfter.TryGetValue(request, out cut))
          cut = int.MaxValue;
        var body = new MemoryStream();
        bool whole = ReadBody(stream, length, body, Math.Min(cut, StopReadingAfter));
        if (StopReadingAfter != int.MaxValue)
          Thread.Sleep(20000);
        int kept = whole ? (int)body.Length : (int)body.Length / Block * Block;
        Received.Write(body.GetBuffer(), 0, kept);
        if (!whole)
          return false;
      }
      if (Received.Length == _size)
        Write(stream, "201 Created", "Content-Type: application/json\r\n", "{\"id\":\"mono-video\"}");
      else
        Write(
          stream,
          "308 Resume Incomplete",
          Received.Length == 0 ? "" : "Range: bytes=0-" + (Received.Length - 1) + "\r\n",
          ""
        );
      return true;
    }

    private static string ReadHead(Stream stream)
    {
      var head = new StringBuilder();
      while (!head.ToString().EndsWith("\r\n\r\n"))
      {
        int value = stream.ReadByte();
        if (value < 0)
          return null;
        head.Append((char)value);
      }
      return head.ToString();
    }

    private static bool ReadBody(Stream stream, long length, Stream output, int cut)
    {
      var buffer = new byte[65536];
      long total = 0;
      while (total < length && total < cut)
      {
        int count = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, Math.Min(length, cut) - total));
        if (count == 0)
          return false;
        if (output != null)
          output.Write(buffer, 0, count);
        total += count;
      }
      return total == length;
    }

    private static void Write(Stream stream, string status, string headers, string body)
    {
      byte[] answer = Encoding.UTF8.GetBytes(
        "HTTP/1.1 " + status + "\r\n" + headers + "Content-Length: " + body.Length + "\r\n\r\n" + body
      );
      stream.Write(answer, 0, answer.Length);
    }

    private static string Header(string head, string name)
    {
      string line = head.Split(new[] { "\r\n" }, StringSplitOptions.None)
        .FirstOrDefault(value => value.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase));
      return line == null ? null : line.Substring(name.Length + 1).Trim();
    }

    public void Dispose() => _listener.Stop();
  }
}
