using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUFReplay.Activity.Tracking;
using TUFReplay.YouTube.Api;
using TUFReplay.YouTube.Auth;
using TUFReplay.YouTube.Models;
using TUFReplay.YouTube.Repositories;
using TUFReplay.YouTube.Uploads;

namespace TUFReplay.YouTube.Retention;

/// <summary>
/// Reads the linked channel and the uploaded videos again about once a week, and forgets what it could
/// not read for thirty days. People rename, hide and delete videos on YouTube and take access back at
/// Google, and neither tells TUFReplay. YouTube's rules ask for both steps
/// (https://developers.google.com/youtube/terms/developer-policies, III.A.3 and III.E.4), and the
/// privacy policy promises them (web/privacy.html).
/// </summary>
internal sealed class StoredDataRefresh : IDisposable
{
  private static readonly TimeSpan ReadAgainAfter = TimeSpan.FromDays(7);

  // The game's start has enough to do.
  private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(1);
  private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(12);

  // A computer that just woke up may still look for its network.
  private static readonly TimeSpan[] TryAgainAfter = { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5) };

  private readonly CancellationTokenSource _closing = new CancellationTokenSource();
  private readonly YouTubeLink _link;
  private readonly IYouTubeApi _youTube;
  private readonly IUploadPause _pause;
  private readonly Func<TimeSpan, CancellationToken, Task> _delay;

  public StoredDataRefresh(
    YouTubeLink link,
    IYouTubeApi youTube,
    IUploadPause pause,
    Func<TimeSpan, CancellationToken, Task> delay = null
  )
  {
    _link = link;
    _youTube = youTube;
    _pause = pause;
    _delay = delay ?? Task.Delay;
  }

  public void Start() => Task.Run(RunAsync);

  private async Task RunAsync()
  {
    for (TimeSpan wait = FirstCheck; !_closing.IsCancellationRequested; wait = CheckEvery)
      try
      {
        await _delay(wait, _closing.Token).ConfigureAwait(false);
        await CheckAsync(_closing.Token).ConfigureAwait(false);
      }
      catch (Exception exception)
      {
        if (!_closing.IsCancellationRequested)
          Main.Instance?.LogException("YouTube/Refresh", exception);
      }
  }

  /// <summary>Goes once through what is stored. The credential store and YouTube only hear of it when something is due.</summary>
  internal async Task CheckAsync(CancellationToken cancellation)
  {
    await StandBackAsync(cancellation).ConfigureAwait(false);
    await ReadAgainAsync(cancellation).ConfigureAwait(false);

    DateTime oldest = DateTime.UtcNow - YouTubeRepository.KeepAtMost;
    _link.ForgetOlderThan(oldest);
    int forgotten = YouTubeRepository.DeleteVideosOlderThan(oldest);
    if (forgotten == 0)
      return;
    Main.Instance?.Log("[YouTube] Forgot videos that could not be read for thirty days. count=" + forgotten);
    ActivityChanges.Notify();
  }

  // What could not be read stays as it is. The next check asks again.
  private async Task ReadAgainAsync(CancellationToken cancellation)
  {
    for (int failures = 0; ; failures++)
    {
      try
      {
        await ReadDueAsync(cancellation).ConfigureAwait(false);
        return;
      }
      catch (Exception exception) when (!cancellation.IsCancellationRequested)
      {
        if (failures == TryAgainAfter.Length || !UploadRetry.MayPass(exception, cancellation))
        {
          if ((exception as YouTubeApiException)?.Describe().Code == YouTubeErrors.LinkExpired)
            _link.MarkExpired();
          Main.Instance?.Log("[YouTube] Could not read the stored channel and videos again: " + exception.Message);
          return;
        }
      }
      await _delay(TryAgainAfter[failures], cancellation).ConfigureAwait(false);
    }
  }

  private async Task ReadDueAsync(CancellationToken cancellation)
  {
    if (!_link.IsUsable)
      return;
    DateTime due = DateTime.UtcNow - ReadAgainAfter;
    if (_link.IsChannelOlderThan(due))
      await ReadChannelAsync(cancellation).ConfigureAwait(false);
    // Reading videos takes the same permission as reading the channel.
    if (_link.ChannelId == null)
      return;
    List<YouTubeVideoRecord> videos = YouTubeRepository.LoadVideosOlderThan(due);
    for (int start = 0; start < videos.Count; start += YouTubeApi.VideosAtOnce)
      await ReadVideosAsync(
          videos.GetRange(start, Math.Min(YouTubeApi.VideosAtOnce, videos.Count - start)),
          cancellation
        )
        .ConfigureAwait(false);
  }

  private async Task ReadChannelAsync(CancellationToken cancellation)
  {
    YouTubeChannelRecord known = _link.Snapshot().Channel;
    YouTubeChannelRecord current;
    try
    {
      current = await AskAsync(token => _youTube.GetOwnChannelAsync(token, cancellation), cancellation)
        .ConfigureAwait(false);
    }
    catch (YouTubeApiException exception) when (exception.Describe().Code == YouTubeErrors.PermissionMissing)
    {
      // The person keeps the channel to themselves. The link works all the same.
      current = null;
    }
    _link.Refresh(known, current ?? new YouTubeChannelRecord());
  }

  private async Task ReadVideosAsync(List<YouTubeVideoRecord> videos, CancellationToken cancellation)
  {
    string channelId = _link.ChannelId;
    IReadOnlyList<UploadedVideo> answer = await AskAsync(
        token => _youTube.ReadVideosAsync(token, videos.Select(video => video.VideoId), cancellation),
        cancellation
      )
      .ConfigureAwait(false);
    // The answer depends on who asks, and that changed in the meantime.
    if (_link.ChannelId != channelId)
      return;

    var found = new Dictionary<string, UploadedVideo>();
    foreach (UploadedVideo video in answer)
      found[video.Id] = video;
    var current = new List<YouTubeVideoRecord>();
    var gone = new List<YouTubeVideoRecord>();
    var changedRuns = new List<string>();
    foreach (YouTubeVideoRecord known in videos)
    {
      if (found.TryGetValue(known.VideoId, out UploadedVideo video))
      {
        YouTubeVideoRecord now = Merge(known, video);
        current.Add(now);
        if (!now.LooksLike(known))
          changedRuns.Add(known.RunId);
      }
      // A channel gets to see all of its own videos, so this one was deleted. One on a channel that was
      // linked before may only be private, and stays until its time is over.
      else if (known.ChannelId == channelId)
      {
        gone.Add(known);
        changedRuns.Add(known.RunId);
      }
    }
    YouTubeRepository.RefreshVideos(current, gone);
    Main.Instance?.Log("[YouTube] Read stored videos again. found=" + current.Count + ", deleted=" + gone.Count);
    if (changedRuns.Count > 0)
      ActivityChanges.Notify(changedRuns.Count == 1 ? changedRuns[0] : null);
  }

  private static YouTubeVideoRecord Merge(YouTubeVideoRecord known, UploadedVideo video) =>
    new YouTubeVideoRecord
    {
      RunId = known.RunId,
      VideoId = known.VideoId,
      Title = video.Title ?? known.Title,
      Privacy = video.Privacy ?? known.Privacy,
      ChannelId = video.ChannelId,
      ChannelTitle = video.ChannelTitle,
      UploadedAtUtc = known.UploadedAtUtc,
    };

  // A token can be refused before its time, when the person took the access back at Google.
  private async Task<T> AskAsync<T>(Func<string, Task<T>> question, CancellationToken cancellation)
  {
    await StandBackAsync(cancellation).ConfigureAwait(false);
    string token = await _link.GetAccessTokenAsync(false, cancellation).ConfigureAwait(false);
    try
    {
      return await question(token).ConfigureAwait(false);
    }
    catch (YouTubeApiException exception) when (exception.StatusCode == 401)
    {
      token = await _link.GetAccessTokenAsync(true, cancellation).ConfigureAwait(false);
    }
    return await question(token).ConfigureAwait(false);
  }

  private Task StandBackAsync(CancellationToken cancellation) =>
    _pause.IsPaused ? _pause.WaitAsync(cancellation) : Task.CompletedTask;

  public void Dispose() => _closing.Cancel();
}
