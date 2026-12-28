using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using TUFReplay.Activity.Tracking;
using TUFReplay.Replay.Export;
using TUFReplay.YouTube.Api;
using TUFReplay.YouTube.Auth;
using TUFReplay.YouTube.Models;
using TUFReplay.YouTube.Repositories;

namespace TUFReplay.YouTube.Uploads;

internal sealed class YouTubeUploadSnapshot
{
  public string Id;
  public string RunId;
  public string LevelName;
  public VideoDetails Details;
  public string State;
  public long UploadedBytes;
  public long TotalBytes;
  public double? BytesPerSecond;

  /// <summary>Known as soon as YouTube has the whole video.</summary>
  public YouTubeVideoRecord Video;

  /// <summary>Null when YouTube picks the picture itself.</summary>
  public YouTubeThumbnailSnapshot Thumbnail;
  public string ErrorCode;
  public string Message;
  public bool CanResume;
}

/// <summary>What became of the chosen picture. The upload itself succeeds without it.</summary>
internal sealed class YouTubeThumbnailSnapshot
{
  public string State;
  public string ErrorCode;
  public string Message;
}

/// <summary>
/// Uploads runs' videos, one at a time, on the thread pool. The upload goes on without the companion
/// and is saved as it runs, so closing the game or losing the connection never costs what already
/// arrived. The last upload stays readable until the next one starts.
/// </summary>
internal sealed class YouTubeUploads : IDisposable
{
  private static readonly TimeSpan ProgressEvery = TimeSpan.FromMilliseconds(250);
  private static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(10);

  // Also covers saving the upload, so one that was cancelled can never be saved again afterwards.
  private readonly object _gate = new object();

  // Held while a change is told, so that the last one told is always the last one made.
  private readonly object _telling = new object();
  private readonly YouTubeLink _link;
  private readonly ResumableUpload _upload;
  private readonly ThumbnailUpload _thumbnail;
  private readonly TimeSpan _progressEvery;
  private Job _job;

  /// <summary>Raised on the thread that made the change; progress about four times a second.</summary>
  public event Action<YouTubeUploadSnapshot> Changed;

  /// <summary>The upload that is running, or the last one.</summary>
  internal Task Work { get; private set; } = Task.CompletedTask;

  public YouTubeUploads(
    YouTubeLink link,
    ResumableUpload upload,
    ThumbnailUpload thumbnail,
    TimeSpan? progressEvery = null
  )
  {
    _link = link;
    _upload = upload;
    _thumbnail = thumbnail;
    _progressEvery = progressEvery ?? ProgressEvery;
  }

  /// <summary>
  /// Brings back the upload that was running when the game closed. It waits to be continued, though not
  /// longer than YouTube's part of it may be kept.
  /// </summary>
  public void Restore()
  {
    UnfinishedUpload unfinished = YouTubeRepository.LoadUnfinished();
    if (unfinished?.Details == null)
      return;
    if (unfinished.StartedAtUtc < DateTime.UtcNow - YouTubeRepository.KeepAtMost)
    {
      YouTubeRepository.DeleteUnfinished(unfinished.Id);
      return;
    }
    lock (_gate)
      _job = new Job(unfinished)
      {
        State = YouTubeUploadStates.Interrupted,
        CanResume = true,
        Video = unfinished.VideoId == null ? null : YouTubeRepository.LoadVideo(unfinished.RunId),
      };
  }

  public YouTubeUploadSnapshot Snapshot()
  {
    lock (_gate)
      return _job == null ? null : Snapshot(_job);
  }

  public YouTubeUploadSnapshot Start(
    string runId,
    string levelName,
    VideoDetails details,
    VideoThumbnail thumbnail = null
  )
  {
    VideoDetailsRules.Check(details);
    string channelId = RequireLink();
    RenderedVideoRecord rendered = RenderedVideoRepository.Get(runId);
    VideoFile file = rendered == null ? null : VideoFile.Read(rendered.Path);
    if (file == null)
      throw new YouTubeException(YouTubeErrors.VideoMissing, "Make this run's video first.");
    var upload = new UnfinishedUpload
    {
      Id = Guid.NewGuid().ToString("N"),
      RunId = runId,
      LevelName = levelName ?? "",
      ChannelId = channelId,
      File = file,
      Details = details,
      Thumbnail = thumbnail,
      StartedAtUtc = DateTime.UtcNow,
    };
    YouTubeRepository.SaveThumbnail(upload);
    return Run(new Job(upload));
  }

  /// <summary>Continues an upload that stopped, from the last byte that arrived.</summary>
  public YouTubeUploadSnapshot Resume(string uploadId)
  {
    string channelId = RequireLink();
    UnfinishedUpload unfinished;
    YouTubeVideoRecord video;
    lock (_gate)
    {
      if (_job == null || _job.Upload.Id != uploadId || !_job.CanResume)
        throw new YouTubeException(YouTubeErrors.UploadNotFound, "This upload can no longer be continued.");
      unfinished = _job.Upload;
      video = _job.Video;
    }
    if (unfinished.VideoId == null && unfinished.ChannelId != channelId)
    {
      // What arrived belongs to the channel that was linked then.
      unfinished.ChannelId = channelId;
      unfinished.SessionUrl = null;
      unfinished.UploadedBytes = 0;
    }
    return Run(new Job(unfinished) { Video = video });
  }

  /// <summary>Stops the upload for good. YouTube drops what arrived by itself.</summary>
  public YouTubeUploadSnapshot Cancel(string uploadId)
  {
    Job job;
    lock (_gate)
    {
      job = _job;
      if (job == null || job.Upload.Id != uploadId)
        throw new YouTubeException(YouTubeErrors.UploadNotFound, "This upload is no longer available.");
      // With the video on YouTube, all that can still be given up is a picture that waits.
      if (job.Video != null && job.State != YouTubeUploadStates.Interrupted)
        return Snapshot(job);
      job.State = job.Video == null ? YouTubeUploadStates.Cancelled : YouTubeUploadStates.Completed;
      job.CanResume = false;
      job.ErrorCode = job.Message = null;
      job.DropThumbnail();
      job.Rate.Reset();
      YouTubeRepository.DeleteUnfinished(job.Upload.Id);
    }
    job.Stop.Cancel();
    return Notify(job);
  }

  /// <summary>The last upload's picture, or null when it has none.</summary>
  public VideoThumbnail Thumbnail(string uploadId)
  {
    lock (_gate)
      return _job != null && _job.Upload.Id == uploadId ? _job.Upload.Thumbnail : null;
  }

  /// <summary>Sends the picture again for a video that is on YouTube without it.</summary>
  public YouTubeUploadSnapshot RetryThumbnail(string uploadId)
  {
    RequireLink();
    Job job;
    lock (_gate)
    {
      job = _job;
      if (
        job == null
        || job.Upload.Id != uploadId
        || job.IsRunning
        || job.ThumbnailState != YouTubeThumbnailStates.Failed
      )
        throw new YouTubeException(YouTubeErrors.UploadNotFound, "This video does not wait for a thumbnail.");
      job.SetThumbnail(YouTubeThumbnailStates.Sending);
      Work = Task.Run(() => SendThumbnailAsync(job));
    }
    return Notify(job);
  }

  public bool IsRunning
  {
    get
    {
      lock (_gate)
        return _job != null && _job.IsRunning;
    }
  }

  /// <summary>Stops and forgets any upload, because the channel is being unlinked.</summary>
  public void Forget()
  {
    Job last;
    lock (_gate)
      last = _job;
    if (last == null)
      return;
    Cancel(last.Upload.Id);
    // Also a picture that is on its way.
    last.Stop.Cancel();
    lock (_gate)
      if (_job == last)
        _job = null;
  }

  private string RequireLink()
  {
    YouTubeLinkSnapshot link = _link.Snapshot();
    if (!link.Available)
      throw new YouTubeException(YouTubeErrors.Unavailable, "This build has no Google OAuth client.");
    if (link.Status != YouTubeLinkStatus.Linked)
      throw new YouTubeException(
        link.Status == YouTubeLinkStatus.Expired ? YouTubeErrors.LinkExpired : YouTubeErrors.NotLinked,
        "Link a YouTube channel first."
      );
    if (link.Channel?.Identified != true)
      throw new YouTubeException(YouTubeErrors.ChannelMissing, "The upload needs an identified channel.");
    return link.Channel.Id;
  }

  private YouTubeUploadSnapshot Run(Job job)
  {
    lock (_gate)
    {
      if (_job != null && _job.IsRunning)
        throw new YouTubeException(YouTubeErrors.UploadBusy, "Another video is still uploading.");
      YouTubeRepository.SaveUnfinished(job.Upload);
      job.State = YouTubeUploadStates.Preparing;
      _job = job;
      Work = Task.Run(() => RunAsync(job));
    }
    Main.Instance?.Log(
      "[YouTube] Upload started. run="
        + job.Upload.RunId
        + ", bytes="
        + job.Upload.File.Size
        + ", continues="
        + (job.Upload.SessionUrl != null)
    );
    return Notify(job);
  }

  private async Task RunAsync(Job job)
  {
    UnfinishedUpload upload = job.Upload;
    try
    {
      if (job.Video == null)
      {
        Uri session = upload.SessionUrl == null ? null : new Uri(upload.SessionUrl);
        UploadedVideo video = await _upload
          .RunAsync(upload.File, upload.Details, session, new Observer(this, job), job.Stop.Token)
          .ConfigureAwait(false);
        KeepVideo(job, video);
      }
      if (upload.Thumbnail != null)
      {
        lock (_gate)
        {
          // The game closes, which leaves the picture to the next start.
          if (!job.IsRunning)
            return;
          job.State = YouTubeUploadStates.Finishing;
          job.SetThumbnail(YouTubeThumbnailStates.Sending);
        }
        Notify(job);
        await SendThumbnailAsync(job).ConfigureAwait(false);
        if (job.Stop.IsCancellationRequested)
          return;
      }
      Complete(job);
    }
    catch (Exception exception)
    {
      // Cancel and Dispose already set what became of the upload.
      if (!job.Stop.IsCancellationRequested)
        Fail(job, exception);
      else
        await CheckCancelledAsync(job).ConfigureAwait(false);
    }
  }

  // Cancelled after the last byte had left, the video can be on YouTube all the same. Then the person
  // has to know, whatever the companion said a moment ago.
  private async Task CheckCancelledAsync(Job job)
  {
    string session;
    lock (_gate)
      session =
        job.State == YouTubeUploadStates.Cancelled && job.Upload.UploadedBytes >= job.Upload.File.Size
          ? job.Upload.SessionUrl
          : null;
    if (session == null)
      return;
    try
    {
      using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(1));
      UploadedVideo video = await _upload
        .FindFinishedAsync(job.Upload.File, new Uri(session), limit.Token)
        .ConfigureAwait(false);
      if (video == null)
        return;
      KeepVideo(job, video);
      Complete(job);
    }
    catch (Exception exception)
    {
      Main.Instance?.Log("[YouTube] Could not check a cancelled upload: " + exception.Message);
    }
  }

  // The run knows its video from here on, whatever becomes of the picture.
  private void KeepVideo(Job job, UploadedVideo video)
  {
    var record = new YouTubeVideoRecord
    {
      RunId = job.Upload.RunId,
      VideoId = video.Id,
      Title = video.Title ?? job.Upload.Details.Title,
      Privacy = video.Privacy ?? job.Upload.Details.Privacy,
      ChannelId = video.ChannelId,
      ChannelTitle = video.ChannelTitle,
      UploadedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
    };
    lock (_gate)
    {
      job.Video = record;
      job.SentBytes = job.Upload.UploadedBytes = job.Upload.File.Size;
      job.Rate.Reset();
      job.Upload.VideoId = video.Id;
      SaveQuietly(() =>
      {
        YouTubeRepository.SaveVideo(record);
        if (job.Upload.Thumbnail != null)
          YouTubeRepository.SaveUnfinished(job.Upload);
      });
    }
    Main.Instance?.Log("[YouTube] Upload finished. run=" + record.RunId + ", video=" + record.VideoId);
  }

  private void Complete(Job job)
  {
    lock (_gate)
    {
      job.State = YouTubeUploadStates.Completed;
      job.CanResume = false;
      SaveQuietly(() => YouTubeRepository.DeleteUnfinished(job.Upload.Id));
    }
    Notify(job);
    ActivityChanges.Notify(job.Upload.RunId);
  }

  // Never throws. Without its picture the video is on YouTube all the same.
  private async Task SendThumbnailAsync(Job job)
  {
    try
    {
      await _thumbnail
        .RunAsync(job.Video.VideoId, job.Upload.Thumbnail, new Observer(this, job).OnState, job.Stop.Token)
        .ConfigureAwait(false);
      lock (_gate)
        job.SetThumbnail(YouTubeThumbnailStates.Set);
      Main.Instance?.Log("[YouTube] Thumbnail set. video=" + job.Video.VideoId);
    }
    catch (Exception exception)
    {
      if (job.Stop.IsCancellationRequested)
        return;
      string code = (exception as YouTubeException)?.Code ?? YouTubeErrors.UploadFailed;
      if (!(exception is YouTubeException))
        Main.Instance?.LogException("YouTube/Thumbnail", exception);
      if (code is YouTubeErrors.LinkExpired or YouTubeErrors.PermissionMissing)
        _link.MarkExpired();
      lock (_gate)
        job.SetThumbnail(YouTubeThumbnailStates.Failed, code, exception.Message);
      Main.Instance?.Log("[YouTube] No thumbnail. code=" + code + ", detail=" + exception.Message);
    }
    Notify(job);
  }

  private void Fail(Job job, Exception exception)
  {
    string code = (exception as YouTubeException)?.Code ?? YouTubeErrors.UploadFailed;
    if (!(exception is YouTubeException))
      Main.Instance?.LogException("YouTube/Upload", exception);
    if (code is YouTubeErrors.LinkExpired or YouTubeErrors.PermissionMissing)
      _link.MarkExpired();
    // These need a new decision about the video or its text, so the same upload cannot go on.
    bool canResume =
      code != YouTubeErrors.VideoMissing
      && code != YouTubeErrors.VideoChanged
      && code != YouTubeErrors.TitleInvalid
      && code != YouTubeErrors.DescriptionInvalid
      && code != YouTubeErrors.TagsInvalid
      && code != YouTubeErrors.DetailsRejected
      && code != YouTubeErrors.UploadRejected;
    lock (_gate)
    {
      if (job.State == YouTubeUploadStates.Cancelled)
        return;
      // An hour without a connection is a pause that waits for the player, not a failure.
      job.State = code == YouTubeErrors.ConnectionLost ? YouTubeUploadStates.Interrupted : YouTubeUploadStates.Failed;
      job.ErrorCode = code;
      job.Message = exception.Message;
      job.CanResume = canResume;
      job.Rate.Reset();
      SaveQuietly(() =>
      {
        if (canResume)
          YouTubeRepository.SaveUnfinished(job.Upload);
        else
          YouTubeRepository.DeleteUnfinished(job.Upload.Id);
      });
    }
    Main.Instance?.Log("[YouTube] Upload stopped. code=" + code + ", detail=" + exception.Message);
    Notify(job);
  }

  private static void SaveQuietly(Action save)
  {
    try
    {
      save();
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("YouTube/Save", exception);
    }
  }

  private YouTubeUploadSnapshot Notify(Job job)
  {
    lock (_telling)
    {
      YouTubeUploadSnapshot snapshot;
      bool current;
      lock (_gate)
      {
        snapshot = Snapshot(job);
        current = _job == job;
      }
      // The companion shows one upload. An older one that turns out finished shows on its run.
      if (current)
        Changed?.Invoke(snapshot);
      return snapshot;
    }
  }

  // Holds _gate.
  private static YouTubeUploadSnapshot Snapshot(Job job) =>
    new YouTubeUploadSnapshot
    {
      Id = job.Upload.Id,
      RunId = job.Upload.RunId,
      LevelName = job.Upload.LevelName,
      Details = job.Upload.Details,
      State = job.State,
      UploadedBytes = job.SentBytes,
      TotalBytes = job.Upload.File.Size,
      BytesPerSecond = job.State == YouTubeUploadStates.Uploading ? job.Rate.BytesPerSecond : null,
      Video = job.Video,
      Thumbnail =
        job.ThumbnailState == null
          ? null
          : new YouTubeThumbnailSnapshot
          {
            State = job.ThumbnailState,
            ErrorCode = job.ThumbnailErrorCode,
            Message = job.ThumbnailMessage,
          },
      ErrorCode = job.ErrorCode,
      Message = job.Message,
      CanResume = job.CanResume,
    };

  /// <summary>Stops the upload without giving it up: it can be continued after the next start.</summary>
  public void Dispose()
  {
    Job job;
    lock (_gate)
    {
      job = _job;
      if (job == null)
        return;
      if (job.IsRunning)
      {
        job.State = YouTubeUploadStates.Interrupted;
        job.CanResume = true;
        SaveQuietly(() => YouTubeRepository.SaveUnfinished(job.Upload));
      }
    }
    job.Stop.Cancel();
  }

  private sealed class Job
  {
    public readonly UnfinishedUpload Upload;
    public readonly CancellationTokenSource Stop = new CancellationTokenSource();
    public readonly TransferRate Rate = new TransferRate();
    public string State;
    public long SentBytes;
    public YouTubeVideoRecord Video;
    public string ThumbnailState;
    public string ThumbnailErrorCode;
    public string ThumbnailMessage;
    public string ErrorCode;
    public string Message;
    public bool CanResume;
    public TimeSpan NextProgress;
    public TimeSpan NextSave;

    public Job(UnfinishedUpload upload)
    {
      Upload = upload;
      SentBytes = upload.UploadedBytes;
      SetThumbnail(upload.Thumbnail == null ? null : YouTubeThumbnailStates.Waiting);
    }

    public void SetThumbnail(string state, string errorCode = null, string message = null)
    {
      ThumbnailState = state;
      ThumbnailErrorCode = errorCode;
      ThumbnailMessage = message;
    }

    public void DropThumbnail()
    {
      Upload.Thumbnail = null;
      SetThumbnail(null);
    }

    public bool IsRunning =>
      State == YouTubeUploadStates.Preparing
      || State == YouTubeUploadStates.Uploading
      || State == YouTubeUploadStates.Paused
      || State == YouTubeUploadStates.Waiting
      || State == YouTubeUploadStates.Finishing;
  }

  private sealed class Observer : IUploadObserver
  {
    private readonly YouTubeUploads _uploads;
    private readonly Job _job;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    public Observer(YouTubeUploads uploads, Job job)
    {
      _uploads = uploads;
      _job = job;
    }

    public void OnState(string state)
    {
      lock (_uploads._gate)
      {
        if (!_job.IsRunning || _job.State == state)
          return;
        _job.State = state;
        _job.Rate.Reset();
      }
      _uploads.Notify(_job);
    }

    public void OnSession(Uri session)
    {
      lock (_uploads._gate)
      {
        if (!_job.IsRunning)
          return;
        _job.Upload.SessionUrl = session?.AbsoluteUri;
        _job.Upload.UploadedBytes = 0;
        SaveQuietly(() => YouTubeRepository.SaveUnfinished(_job.Upload));
      }
    }

    public void OnProgress(long bytes)
    {
      TimeSpan now = _clock.Elapsed;
      lock (_uploads._gate)
      {
        if (!_job.IsRunning)
          return;
        _job.Upload.UploadedBytes = bytes;
        // Bytes that did not arrive are sent again. The number the player sees waits for them
        // instead of jumping back, unless YouTube lost everything.
        _job.SentBytes = bytes == 0 ? 0 : Math.Max(_job.SentBytes, bytes);
        _job.Rate.Add(now, bytes);
        // Only for showing how far it got if the game is killed; YouTube knows the real position.
        if (now >= _job.NextSave)
        {
          _job.NextSave = now + SaveEvery;
          SaveQuietly(() => YouTubeRepository.SaveUnfinished(_job.Upload));
        }
        if (now < _job.NextProgress)
          return;
        _job.NextProgress = now + _uploads._progressEvery;
      }
      _uploads.Notify(_job);
    }
  }
}
