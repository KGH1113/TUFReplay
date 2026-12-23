using System;
using System.IO;
using System.Threading.Tasks;
using AdofaiIpc;
using TUFReplay.Composition;
using TUFReplay.Replay.Export;
using TUFReplay.Shared.Ipc.Generated;
using TUFReplay.YouTube;
using TUFReplay.YouTube.Auth;
using TUFReplay.YouTube.Models;
using TUFReplay.YouTube.Uploads;
using static TUFReplay.Shared.Ipc.IpcDtoMapper;

namespace TUFReplay.Shared.Ipc;

// Rendered videos and their way to YouTube. None of it needs the game thread.
public sealed partial class TUFReplayIpcFeature
{
  private void RegisterYouTubeHandlers()
  {
    Register(ReplayApiMethods.ReadRenderedVideo, (r, _) => ReadRenderedVideo(Required(r.RunId)));
    Register(ReplayApiMethods.ReadRenderedVideoFile, (r, _) => ReadRenderedVideoFile(Required(r.RunId)));
    Register(
      ReplayApiMethods.RevealRenderedVideo,
      (r, _) => RenderJobCoordinator.OpenFile(RequireRenderedVideo(Required(r.RunId)).Path, reveal: true)
    );
    RegisterYouTube(ReplayApiMethods.ReadYouTubeLink, (_, youTube) => Map(youTube.Link.Snapshot()));
    RegisterYouTube(ReplayApiMethods.StartYouTubeLink, (_, youTube) => Map(youTube.StartLink()));
    RegisterYouTube(ReplayApiMethods.CancelYouTubeLink, (_, youTube) => Map(youTube.Link.Cancel()));
    RegisterYouTube(ReplayApiMethods.UnlinkYouTube, (_, youTube) => Map(youTube.Unlink()));
    RegisterYouTube(ReplayApiMethods.ReadYouTubeUpload, (_, youTube) => Map(youTube.Uploads.Snapshot()));
    RegisterYouTube(
      ReplayApiMethods.SendYouTubeThumbnail,
      (r, youTube) =>
      {
        youTube.Thumbnails.Add(Required(r.ThumbnailId, YouTubeErrors.ThumbnailInvalid), r.Offset, r.Data);
        return IpcUnit.Value;
      }
    );
    RegisterYouTube(
      ReplayApiMethods.StartYouTubeUpload,
      (r, youTube) =>
        Map(
          youTube.Uploads.Start(
            Required(r.RunId),
            r.LevelName,
            FromApi(r.Details),
            youTube.Thumbnails.Take(r.ThumbnailId.IsSpecified ? r.ThumbnailId.Value : null)
          )
        )
    );
    RegisterYouTube(
      ReplayApiMethods.ResumeYouTubeUpload,
      (r, youTube) => Map(youTube.Uploads.Resume(Required(r.UploadId, YouTubeErrors.UploadNotFound)))
    );
    RegisterYouTube(
      ReplayApiMethods.CancelYouTubeUpload,
      (r, youTube) => Map(youTube.Uploads.Cancel(Required(r.UploadId, YouTubeErrors.UploadNotFound)))
    );
    RegisterYouTube(
      ReplayApiMethods.ReadYouTubeThumbnail,
      (r, youTube) => ThumbnailFile(youTube.Uploads.Thumbnail(Required(r.UploadId, YouTubeErrors.UploadNotFound)))
    );
    RegisterYouTube(
      ReplayApiMethods.RetryYouTubeThumbnail,
      (r, youTube) => Map(youTube.Uploads.RetryThumbnail(Required(r.UploadId, YouTubeErrors.UploadNotFound)))
    );
  }

  private void RegisterYouTube<TRequest, TResult>(
    IpcMethod<TRequest, TResult> method,
    Func<TRequest, YouTubeFeature, TResult> handler
  ) =>
    Register(
      method,
      (request, _) =>
      {
        try
        {
          return handler(request, FeatureRegistry.YouTube);
        }
        catch (YouTubeException exception)
        {
          throw IpcDomainError.Create(exception.Code, exception.Message);
        }
      }
    );

  private static RenderedVideo ReadRenderedVideo(string runId)
  {
    RenderedVideoRecord video = RenderedVideoRepository.Get(runId);
    VideoFile file = video == null ? null : VideoFile.Read(video.Path);
    return file == null
      ? null
      : new RenderedVideo
      {
        RunId = video.RunId,
        FileName = Path.GetFileName(video.Path),
        Directory = Path.GetDirectoryName(video.Path),
        SizeBytes = file.Size,
        Width = video.Width,
        Height = video.Height,
        FrameRate = video.FrameRate,
        RenderedAtUtc = video.RenderedAtUtc,
      };
  }

  private static IpcFile ThumbnailFile(VideoThumbnail thumbnail) =>
    thumbnail == null
      ? null
      : IpcFile.FromStream(
        new MemoryStream(thumbnail.Image, writable: false),
        thumbnail.Image.Length,
        "thumbnail" + (thumbnail.ContentType == "image/png" ? ".png" : ".jpg"),
        thumbnail.ContentType
      );

  private static IpcFile ReadRenderedVideoFile(string runId)
  {
    VideoFile file = RequireRenderedVideo(runId);
    return IpcFile.FromPath(file.Path, file.ContentType);
  }

  private static VideoFile RequireRenderedVideo(string runId)
  {
    RenderedVideoRecord video = RenderedVideoRepository.Get(runId);
    return (video == null ? null : VideoFile.Read(video.Path))
      ?? throw IpcDomainError.Create(YouTubeErrors.VideoMissing, "The rendered video no longer exists.");
  }

  private void OnYouTubeLinkChanged(YouTubeLinkSnapshot link)
  {
    YouTubeLinkState value = Map(link);
    Publish(app => app.YouTubeLinkChangedAsync(new YouTubeLinkChangedRequest { Value = value }, app.CancellationToken));
  }

  private void OnYouTubeUploadChanged(YouTubeUploadSnapshot upload)
  {
    YouTubeUploadState value = Map(upload);
    Publish(app =>
      app.YouTubeUploadChangedAsync(new YouTubeUploadChangedRequest { Value = value }, app.CancellationToken)
    );
  }

  // A companion that just connected learns about a link or an upload that is already going on. Kept
  // off the game thread, since reading the state can wait for an upload that is being saved.
  private void SendYouTubeState(ReplayApiApp app) =>
    Task.Run(() =>
    {
      YouTubeFeature youTube = FeatureRegistry.YouTube;
      if (!_active || youTube == null)
        return;
      YouTubeLinkState link = Map(youTube.Link.Snapshot());
      Notify(() => app.YouTubeLinkChangedAsync(new YouTubeLinkChangedRequest { Value = link }, app.CancellationToken));
      YouTubeUploadState upload = Map(youTube.Uploads.Snapshot());
      if (upload != null)
        Notify(() =>
          app.YouTubeUploadChangedAsync(new YouTubeUploadChangedRequest { Value = upload }, app.CancellationToken)
        );
    });
}
