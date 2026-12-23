using System;
using System.Threading;
using System.Threading.Tasks;
using TUFReplay.YouTube.Api;
using TUFReplay.YouTube.Auth;
using TUFReplay.YouTube.Models;

namespace TUFReplay.YouTube.Uploads;

internal static class YouTubeThumbnailStates
{
  public const string Waiting = "waiting";
  public const string Sending = "sending";
  public const string Set = "set";
  public const string Failed = "failed";
}

/// <summary>
/// Gives a video on YouTube its picture, or ends with a <see cref="YouTubeException"/>. It only tries
/// for a moment: the video is there either way, and the person can send the picture again.
/// </summary>
internal sealed class ThumbnailUpload
{
  // With the waits in between, about a quarter of a minute.
  private const int MaximumFailures = 4;

  private readonly IYouTubeApi _api;
  private readonly Func<bool, CancellationToken, Task<string>> _accessToken;
  private readonly IUploadPause _pause;
  private readonly Func<TimeSpan, CancellationToken, Task> _delay;

  /// <param name="accessToken">Gives an access token; true asks for a new one after a refusal.</param>
  public ThumbnailUpload(
    IYouTubeApi api,
    Func<bool, CancellationToken, Task<string>> accessToken,
    IUploadPause pause,
    Func<TimeSpan, CancellationToken, Task> delay = null
  )
  {
    _api = api;
    _accessToken = accessToken;
    _pause = pause;
    _delay = delay ?? Task.Delay;
  }

  /// <param name="onState">Told when it stands back for the game (paused) and when it goes on (finishing).</param>
  public async Task RunAsync(
    string videoId,
    VideoThumbnail thumbnail,
    Action<string> onState,
    CancellationToken cancellation
  )
  {
    bool renewToken = false;
    int failures = 0;
    while (true)
    {
      cancellation.ThrowIfCancellationRequested();
      try
      {
        if (_pause.IsPaused)
        {
          onState(YouTubeUploadStates.Paused);
          await _pause.WaitAsync(cancellation).ConfigureAwait(false);
          onState(YouTubeUploadStates.Finishing);
        }
        string accessToken = await _accessToken(renewToken, cancellation).ConfigureAwait(false);
        await _api.SetThumbnailAsync(accessToken, videoId, thumbnail, cancellation).ConfigureAwait(false);
        return;
      }
      catch (YouTubeApiException exception) when (exception.StatusCode == 401 && !renewToken)
      {
        renewToken = true;
      }
      catch (Exception exception)
        when (failures < MaximumFailures && (UploadRetry.MayPass(exception, cancellation) || IsNotThereYet(exception)))
      {
        failures++;
        await _delay(UploadRetry.Backoff(failures), cancellation).ConfigureAwait(false);
      }
      catch (YouTubeApiException exception)
      {
        throw exception.Describe();
      }
      catch (GoogleOAuthException exception)
      {
        throw new YouTubeException(YouTubeErrors.UploadFailed, exception.Message, exception);
      }
      catch (Exception exception) when (UploadRetry.MayPass(exception, cancellation))
      {
        throw new YouTubeException(YouTubeErrors.ConnectionLost, exception.Message, exception);
      }
    }
  }

  // Right after its upload, not every part of YouTube knows the video.
  private static bool IsNotThereYet(Exception exception) => exception is YouTubeApiException { StatusCode: 404 };
}
