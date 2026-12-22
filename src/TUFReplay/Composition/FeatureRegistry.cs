using System.Linq;
using HarmonyLib;
using TUFReplay.Calibration.Sessions;
using TUFReplay.Composition;
using TUFReplay.Microphone.Permissions;
using TUFReplay.Microphone.Recording;
using TUFReplay.Recording.Sessions;
using TUFReplay.Replay.Export;
using TUFReplay.Replay.Sessions;
using TUFReplay.Shared.Ipc;
using TUFReplay.Shared.Media;
using TUFReplay.Shared.Threading;
using TUFReplay.Webcam.Playback;
using TUFReplay.Webcam.Recording;
using TUFReplay.YouTube;

namespace TUFReplay.Composition;

public static class FeatureRegistry
{
  private const string HarmonyId = "TUFReplay";
  private static Harmony _harmony;

  public static TUFReplayIpcFeature Ipc { get; private set; }
  public static RecordingFeature Recording { get; private set; }
  public static ReplayFeature Replay { get; private set; }
  public static MicrophoneRecordingFeature MicrophoneRecording { get; private set; }
  public static MicrophoneCalibrationFeature MicrophoneCalibration { get; private set; }
  public static WebcamRecordingFeature WebcamRecording { get; private set; }
  public static YouTubeFeature YouTube { get; private set; }

  public static void Initialize()
  {
    if (_harmony != null)
      return;

    Ipc = new TUFReplayIpcFeature();
    Recording = new RecordingFeature();
    Replay = new ReplayFeature();
    MicrophoneRecording = new MicrophoneRecordingFeature();
    MicrophoneCalibration = new MicrophoneCalibrationFeature();
    WebcamRecording = new WebcamRecordingFeature();
    YouTube = new YouTubeFeature();

    _harmony = new Harmony(HarmonyId);
    GameplayIdleGate.WorkFailed += LogDeferredWorkFailure;
    try
    {
      _harmony.PatchAll(typeof(FeatureRegistry).Assembly);
      if (!_harmony.GetPatchedMethods().Any())
        throw new System.InvalidOperationException("Harmony did not apply any TUFReplay patches.");
      MicrophoneRecording.Enable();
      MicrophoneCalibration.Enable();
      FfmpegInstallCoordinator.Initialize();
      TUFReplay.Shared.Downloads.DownloadCenterCoordinator.Initialize();
      WebcamRecording.Enable();
      Recording.Enable();
      Replay.Enable();
      MicrophonePermissionWarningCoordinator.Initialize();
      RenderJobCoordinator.Initialize();
      YouTube.Enable();
      Ipc.Enable();
    }
    catch
    {
      Shutdown();
      throw;
    }
  }

  public static void Shutdown()
  {
    // Let held background work run instead of waiting for gameplay that has ended.
    GameplayIdleGate.Release();
    GameplayIdleGate.WorkFailed -= LogDeferredWorkFailure;
    RenderJobCoordinator.Shutdown();
    Ipc?.Disable();
    YouTube?.Disable();
    MicrophonePermissionWarningCoordinator.Shutdown();
    CameraFirstRunCoordinator.Shutdown();
    Replay?.Disable();
    Recording?.Disable();
    MicrophoneCalibration?.Disable();
    MicrophoneRecording?.Disable();
    WebcamRecording?.Disable();
    FfmpegInstallCoordinator.Shutdown();
    TUFReplay.Shared.Downloads.DownloadCenterCoordinator.Shutdown();

    _harmony?.UnpatchAll(HarmonyId);
    _harmony = null;

    Replay = null;
    MicrophoneRecording = null;
    MicrophoneCalibration = null;
    WebcamRecording = null;
    YouTube = null;
    Recording = null;
    Ipc = null;
  }

  private static void LogDeferredWorkFailure(System.Exception exception) =>
    Main.Instance?.LogException("GameplayIdleGate", exception);
}
