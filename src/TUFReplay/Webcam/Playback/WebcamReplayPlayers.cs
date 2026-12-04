using System.IO;
using System.Runtime.InteropServices;
using TUFReplay.Shared.Media;
using TUFReplay.Webcam.Repositories;

namespace TUFReplay.Webcam.Playback;

internal static class WebcamReplayPlayers
{
  // Unity's VideoPlayer plays the H.264 recordings on macOS and Windows; on Linux it decodes
  // only VP8, so FFmpeg, which recorded them, plays them back.
  public static IReplayWebcamPlayer Create(WebcamRecordingLease lease)
  {
    if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
      return new WebcamReplayPlayer(lease);
    FfmpegInstallState ffmpeg = FfmpegInstallCoordinator.Status();
    if (!ffmpeg.Available || string.IsNullOrEmpty(ffmpeg.Path))
      throw new IOException("FFmpeg is not installed: " + (ffmpeg.Error ?? ffmpeg.Status));
    return new FfmpegWebcamReplayPlayer(lease, ffmpeg.Path);
  }
}
