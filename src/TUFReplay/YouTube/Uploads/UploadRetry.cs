using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using TUFReplay.YouTube.Api;

namespace TUFReplay.YouTube.Uploads;

/// <summary>Which failures of a request to YouTube are worth another try, and when.</summary>
internal static class UploadRetry
{
  private static readonly Random Jitter = new Random();

  // Lost connections surface in different exceptions on .NET and on Unity's Mono.
  public static bool MayPass(Exception exception, CancellationToken cancellation) =>
    !cancellation.IsCancellationRequested
    && (
      exception is HttpRequestException
      || exception is IOException
      || exception is SocketException
      || exception is WebException
      || exception is ObjectDisposedException
      || exception is OperationCanceledException
      || exception is YouTubeApiException { IsTemporary: true }
    );

  /// <summary>1, 2, 4 … 60 seconds, each with up to a second more so that not everyone returns at once.</summary>
  public static TimeSpan Backoff(int failures) =>
    TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, Math.Min(failures - 1, 6))) + Jitter.NextDouble());
}
