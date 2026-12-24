using System;
using System.Diagnostics;
using TUFReplay.Replay.Export;
using TUFReplay.Shared.Media;

namespace TUFReplay;

public static class FfmpegApi
{
  /// <summary>Requests background verification of a shared installation. Safe from any thread.</summary>
  public static void NotifyInstallationCompleted(string platform, string executablePath) =>
    FfmpegInstallCoordinator.NotifySharedInstallationCompleted(platform, executablePath);

  internal static void NotifyOtherMod(string platform, string executablePath)
  {
    try
    {
      OrbitRenderClient
        .RunningAssembly?.GetType("OrbitRender.FfmpegApi")
        ?.GetMethod(nameof(NotifyInstallationCompleted))
        ?.Invoke(null, new object[] { platform, executablePath });
    }
    catch (Exception error)
    {
      Trace.TraceWarning("[FFmpeg] OrbitRender completion notification failed: " + error);
    }
  }
}
