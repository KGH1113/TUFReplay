using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TUFReplay.YouTube.Auth;

/// <summary>
/// The address on this computer that Google sends the browser back to. It only listens on 127.0.0.1,
/// on a free port, while a sign-in needs it. Any local page can reach it, so only a request that
/// carries a state someone waits for counts; everything else is turned away.
/// </summary>
internal sealed class LoopbackCallbackListener : IDisposable
{
  private const int MaximumRequestBytes = 16 * 1024;
  private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

  private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
  private readonly ConcurrentDictionary<string, TaskCompletionSource<BrowserRequest>> _waiting =
    new ConcurrentDictionary<string, TaskCompletionSource<BrowserRequest>>(StringComparer.Ordinal);

  public LoopbackCallbackListener()
  {
    _listener.Start();
    Address = "http://127.0.0.1:" + ((IPEndPoint)_listener.LocalEndpoint).Port;
    _ = AcceptAsync();
  }

  public string Address { get; }

  /// <summary>The first request that carries <paramref name="state"/>. The caller answers it.</summary>
  public async Task<BrowserRequest> WaitAsync(string state, CancellationToken cancellation)
  {
    var received = new TaskCompletionSource<BrowserRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
    _waiting[state] = received;
    using (cancellation.Register(() => received.TrySetCanceled()))
      return await received.Task.ConfigureAwait(false);
  }

  // Browsers open spare connections and leave them silent, so each one is read on its own.
  private async Task AcceptAsync()
  {
    while (true)
    {
      TcpClient client;
      try
      {
        client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
      }
      catch (Exception exception) when (exception is ObjectDisposedException || exception is SocketException)
      {
        return;
      }
      _ = AnswerAsync(client);
    }
  }

  private async Task AnswerAsync(TcpClient client)
  {
    try
    {
      var request = new BrowserRequest(client, await ReadHeadAsync(client).ConfigureAwait(false));
      if (
        request.State != null
        && _waiting.TryRemove(request.State, out TaskCompletionSource<BrowserRequest> received)
        && received.TrySetResult(request)
      )
        return; // Whoever waited for it answers it.
      await request.TurnAwayAsync().ConfigureAwait(false);
    }
    catch (Exception exception) when (exception is IOException || exception is ObjectDisposedException) { }
    client.Dispose();
  }

  /// <summary>The request up to the end of its headers; empty when it does not arrive in time.</summary>
  private static async Task<string> ReadHeadAsync(TcpClient client)
  {
    using var timeout = new CancellationTokenSource(RequestTimeout);
    // Closing the connection is what ends a read that never gets data on every runtime.
    using (timeout.Token.Register(client.Close))
    {
      NetworkStream stream = client.GetStream();
      var buffer = new byte[MaximumRequestBytes];
      int length = 0;
      while (length < buffer.Length)
      {
        int count = await stream.ReadAsync(buffer, length, buffer.Length - length).ConfigureAwait(false);
        if (count == 0)
          break;
        length += count;
        string text = Encoding.ASCII.GetString(buffer, 0, length);
        if (text.Contains("\r\n\r\n"))
          return text;
      }
      return "";
    }
  }

  public void Dispose()
  {
    _listener.Stop();
    foreach (TaskCompletionSource<BrowserRequest> waiting in _waiting.Values)
      waiting.TrySetCanceled();
  }
}

/// <summary>One request of the browser, kept open until there is something to show for it.</summary>
internal sealed class BrowserRequest : IDisposable
{
  private readonly TcpClient _client;
  private readonly Dictionary<string, string> _query = new Dictionary<string, string>(StringComparer.Ordinal);

  internal BrowserRequest(TcpClient client, string head)
  {
    _client = client;
    string[] lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
    string[] requestLine = lines[0].Split(' ');
    if (requestLine.Length == 3 && requestLine[0] == "GET" && requestLine[1].StartsWith("/?", StringComparison.Ordinal))
      ReadQuery(requestLine[1].Substring(2));
    foreach (string line in lines)
      if (line.StartsWith("Accept-Language:", StringComparison.OrdinalIgnoreCase))
        PrefersKorean = line.Substring("Accept-Language:".Length)
          .TrimStart()
          .StartsWith("ko", StringComparison.OrdinalIgnoreCase);
  }

  public string State => Read("state");
  public string Code => Read("code");

  /// <summary>Google's reason when there is no code, such as access_denied.</summary>
  public string Error => Read("error");

  /// <summary>The browser's first language is Korean.</summary>
  public bool PrefersKorean { get; }

  public Task ShowAsync(string html) => SendAsync("200 OK", "", html);

  /// <summary>Sends the tab on to another page.</summary>
  public Task RedirectAsync(string address) => SendAsync("302 Found", "\r\nLocation: " + address, "");

  internal Task TurnAwayAsync() => SendAsync("404 Not Found", "", "");

  private async Task SendAsync(string status, string headers, string html)
  {
    byte[] body = Encoding.UTF8.GetBytes(html);
    byte[] head = Encoding.ASCII.GetBytes(
      "HTTP/1.1 "
        + status
        + headers
        + "\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: "
        + body.Length
        + "\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff"
        + "\r\nContent-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; img-src data:"
        + "\r\nConnection: close\r\n\r\n"
    );
    try
    {
      NetworkStream stream = _client.GetStream();
      await stream.WriteAsync(head, 0, head.Length).ConfigureAwait(false);
      await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
      await stream.FlushAsync().ConfigureAwait(false);
      _client.Client.Shutdown(SocketShutdown.Send);
    }
    catch (Exception exception)
      when (exception is IOException || exception is ObjectDisposedException || exception is SocketException)
    {
      // The tab was closed. The sign-in itself does not depend on it.
    }
  }

  private void ReadQuery(string query)
  {
    foreach (string pair in query.Split('&'))
    {
      int separator = pair.IndexOf('=');
      if (separator > 0)
        _query[pair.Substring(0, separator)] = Uri.UnescapeDataString(pair.Substring(separator + 1).Replace('+', ' '));
    }
  }

  private string Read(string name) => _query.TryGetValue(name, out string value) && value.Length > 0 ? value : null;

  public void Dispose() => _client.Dispose();
}
