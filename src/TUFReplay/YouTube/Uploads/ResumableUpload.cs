using System;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using TUFReplay.YouTube.Api;
using TUFReplay.YouTube.Auth;
using TUFReplay.YouTube.Models;

namespace TUFReplay.YouTube.Uploads;

internal static class YouTubeUploadStates
{
  public const string Preparing = "preparing";
  public const string Uploading = "uploading";
  public const string Paused = "paused";
  public const string Waiting = "waiting";
  public const string Interrupted = "interrupted";
  public const string Completed = "completed";
  public const string Failed = "failed";
  public const string Cancelled = "cancelled";
}

/// <summary>Follows an upload while it runs.</summary>
internal interface IUploadObserver
{
  /// <summary>One of preparing, uploading, paused and waiting.</summary>
  void OnState(string state);

  /// <summary>YouTube opened a place for the bytes, or null when it no longer has the last one.</summary>
  void OnSession(Uri session);

  /// <summary>How many bytes have left so far. It goes back when some of them did not arrive.</summary>
  void OnProgress(long bytes);
}

/// <summary>
/// Brings one file to YouTube with its resumable upload protocol. It sends the file in ranges, asks
/// YouTube where to go on after anything went wrong, and stands back while the game is played.
/// It ends with the video, or with a <see cref="YouTubeException"/> when trying again cannot help.
/// </summary>
internal sealed class ResumableUpload
{
  /// <summary>YouTube takes multiples of 256 KiB. After each range it confirms what arrived.</summary>
  internal const long RangeBytes = 64L * 1024 * 1024;

  // With a minute between tries at the end, this gives a lost connection about an hour to return.
  private const int MaximumFailures = 64;
  private const int MaximumRestarts = 3;

  private readonly IYouTubeApi _api;
  private readonly Func<bool, CancellationToken, Task<string>> _accessToken;
  private readonly IUploadPause _pause;
  private readonly Func<TimeSpan, CancellationToken, Task> _delay;
  private readonly long _rangeBytes;

  /// <param name="accessToken">Gives an access token; true asks for a new one after a refusal.</param>
  public ResumableUpload(
    IYouTubeApi api,
    Func<bool, CancellationToken, Task<string>> accessToken,
    IUploadPause pause,
    Func<TimeSpan, CancellationToken, Task> delay = null,
    long rangeBytes = RangeBytes
  )
  {
    _api = api;
    _accessToken = accessToken;
    _pause = pause;
    _delay = delay ?? Task.Delay;
    _rangeBytes = rangeBytes;
  }

  public async Task<UploadedVideo> RunAsync(
    VideoFile video,
    VideoDetails details,
    Uri session,
    IUploadObserver observer,
    CancellationToken cancellation
  )
  {
    using FileStream file = video.Open();
    long next = 0;
    long furthest = 0;
    // What arrived is only known right after YouTube said so. Otherwise it is asked first.
    bool nextIsKnown = false;
    bool renewToken = false;
    int failures = 0;
    int restarts = 0;

    while (true)
    {
      cancellation.ThrowIfCancellationRequested();
      try
      {
        if (_pause.IsPaused)
        {
          observer.OnState(YouTubeUploadStates.Paused);
          await _pause.WaitAsync(cancellation).ConfigureAwait(false);
        }
        string accessToken = await _accessToken(renewToken, cancellation).ConfigureAwait(false);
        if (session == null)
        {
          observer.OnState(YouTubeUploadStates.Preparing);
          session = await _api.StartUploadAsync(accessToken, details, video.Size, video.ContentType, cancellation)
            .ConfigureAwait(false);
          observer.OnSession(session);
          next = furthest = 0;
          nextIsKnown = true;
        }

        UploadProgress progress;
        if (nextIsKnown)
        {
          observer.OnState(YouTubeUploadStates.Uploading);
          nextIsKnown = false;
          if (next >= video.Size)
            throw new HttpRequestException("YouTube has the whole video but has not finished it yet.");
          progress = await SendRangeAsync(accessToken, session, file, video, next, observer, cancellation)
            .ConfigureAwait(false);
        }
        else
          progress = await _api.ReadUploadAsync(accessToken, session, video.Size, cancellation).ConfigureAwait(false);

        renewToken = false;
        if (progress.Video != null)
          return progress.Video;
        next = progress.NextByte;
        nextIsKnown = true;
        observer.OnProgress(next);
        if (next > furthest)
        {
          furthest = next;
          failures = 0;
        }
      }
      catch (UploadPausedException) { }
      catch (YouTubeApiException exception) when (exception.StatusCode == 401 && !renewToken)
      {
        // The token can end between two ranges, however much time it had left.
        renewToken = true;
      }
      catch (YouTubeApiException exception) when (SessionIsGone(exception, session) && restarts < MaximumRestarts)
      {
        restarts++;
        session = null;
        observer.OnSession(null);
        observer.OnProgress(0);
      }
      catch (YouTubeApiException exception) when (!exception.IsTemporary)
      {
        throw exception.Describe();
      }
      catch (GoogleOAuthException exception)
      {
        throw new YouTubeException(YouTubeErrors.UploadFailed, exception.Message, exception);
      }
      catch (Exception exception) when (MayPass(exception, cancellation))
      {
        if (++failures > MaximumFailures)
          throw new YouTubeException(YouTubeErrors.ConnectionLost, exception.Message, exception);
        observer.OnState(YouTubeUploadStates.Waiting);
        await _delay(Backoff(failures), cancellation).ConfigureAwait(false);
      }
    }
  }

  /// <summary>The video, if YouTube already has all of it; null otherwise. Asks once.</summary>
  public async Task<UploadedVideo> FindFinishedAsync(VideoFile video, Uri session, CancellationToken cancellation)
  {
    string accessToken = await _accessToken(false, cancellation).ConfigureAwait(false);
    UploadProgress progress = await _api.ReadUploadAsync(accessToken, session, video.Size, cancellation)
      .ConfigureAwait(false);
    return progress.Video;
  }

  private Task<UploadProgress> SendRangeAsync(
    string accessToken,
    Uri session,
    FileStream file,
    VideoFile video,
    long offset,
    IUploadObserver observer,
    CancellationToken cancellation
  )
  {
    long sent = offset;
    return _api.SendAsync(
      accessToken,
      session,
      new UploadRange
      {
        File = file,
        Offset = offset,
        Length = Math.Min(_rangeBytes, video.Size - offset),
        Total = video.Size,
        ContentType = video.ContentType,
        Sent = count => observer.OnProgress(sent += count),
        ShouldPause = () => _pause.IsPaused,
      },
      cancellation
    );
  }

  // The bytes YouTube kept for this upload expire after about a week. Without them it starts again.
  private static bool SessionIsGone(YouTubeApiException exception, Uri session) =>
    session != null && (exception.StatusCode == 404 || exception.StatusCode == 410);

  // Lost connections surface in different exceptions on .NET and on Unity's Mono.
  private static bool MayPass(Exception exception, CancellationToken cancellation) =>
    !cancellation.IsCancellationRequested
    && (
      exception is HttpRequestException
      || exception is IOException
      || exception is SocketException
      || exception is System.Net.WebException
      || exception is ObjectDisposedException
      || exception is OperationCanceledException
      || exception is YouTubeApiException
    );

  /// <summary>1, 2, 4 … 60 seconds, each with up to a second more so that not everyone returns at once.</summary>
  private static TimeSpan Backoff(int failures) =>
    TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, Math.Min(failures - 1, 6))) + Jitter.NextDouble());

  private static readonly Random Jitter = new Random();
}
