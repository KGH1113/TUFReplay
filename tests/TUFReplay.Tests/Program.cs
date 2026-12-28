using TUFReplay.Shared.Database;

internal static class Program
{
  private static int Main(string[] args)
  {
    string root = Path.Combine(Path.GetTempPath(), "tufreplay-tests-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    try
    {
      if (args.Length == 1 && args[0] == "--ffmpeg")
      {
        ManagedFfmpegSuite.RunAll(root);
        return 0;
      }
      if (args.Length == 1 && args[0] == "--renderer")
      {
        ManagedRendererSuite.RunAll(root);
        return 0;
      }
      if (args.Length == 1 && args[0] == "--youtube")
      {
        NativeSqliteLoader.Initialize();
        LinuxCredentialStoreSuite.RunAll(root);
        YouTubeLinkSuite.RunAll(root);
        YouTubeUploadSuite.RunAll(root);
        YouTubeDataRefreshSuite.RunAll(root);
        return 0;
      }
      // Linux devices, the system SQLite and the Linux camera relay, without the macOS test natives.
      if (args.Length == 1 && args[0] == "--linux")
      {
        LinuxNativeInputSuite.RunAll(requireDevices: true);
        FfmpegCameraModeSuite.RunAll();
        FfmpegCameraFrameRateSuite.RunAll();
        CameraEncoderSuite.RunAll();
        FfmpegCameraRecordingSuite.RunAll(root);
        Mp4CameraDurationSuite.RunAll(root);
        RenderWebcamSuite.RunAll(root);
        LinuxWebcamSuite.RunAll(root);
        LinuxCredentialStoreSuite.RunAll(root);
        Console.WriteLine("TUFReplay Linux tests passed.");
        return 0;
      }
      NativeSqliteLoader.Initialize();
      MicrophonePermissionWarningSuite.RunAll();
      MicrophoneCalibrationSuite.RunAll(root);
      WebcamSuite.RunAll(root);
      FfmpegCameraModeSuite.RunAll();
      FfmpegCameraFrameRateSuite.RunAll();
      CameraEncoderSuite.RunAll();
      FfmpegCameraRecordingSuite.RunAll(root);
      Mp4CameraDurationSuite.RunAll(root);
      LinuxWebcamSuite.RunAll(root);
      ManagedFfmpegSuite.RunAll(root);
      ManagedRendererSuite.RunAll(root);
      WebcamCropSuite.RunAll();
      WebcamOverlayInteractionSuite.RunAll();
      RenderBundleSuite.RunAll();
      RunJudgmentTimelineSuite.RunAll();
      ReplayHitMarginSuite.RunAll();
      ReplayTimelineSuite.RunAll();
      ReplayHitAnglesSuite.RunAll();
      ReplayTimelineRangeSuite.RunAll();
      GameplayChartHashSuite.RunAll();
      ActivityDatabaseSuite.RunAll(root);
      TufLevelIdSuite.RunAll(root);
      RunRecordManagementSuite.RunAll(root);
      RunUnavailableReasonSuite.RunAll(root);
      FailedRunJudgmentSuite.RunAll(root);
      RunEndSaveSuite.RunAll(root);
      MicrophoneDatabaseSuite.RunAll(root);
      DatabaseConcurrencySuite.RunAll(root);
      ReplayApiSuite.RunAll(root);
      RenderHostSuite.RunAll(root);
      RenderWebcamSuite.RunAll(root);
      LinuxCredentialStoreSuite.RunAll(root);
      YouTubeLinkSuite.RunAll(root);
      YouTubeUploadSuite.RunAll(root);
      YouTubeDataRefreshSuite.RunAll(root);
      ActivityChartDownloadSuite.RunAll();
      ReplayNativeInputSuite.RunAll();
      LinuxNativeInputSuite.RunAll();
      ElementAttemptsSuite.RunAll();
      CGEventCaptureRegressionSuite.RunAll();
      PerformanceRegressionSuite.RunAll(root);
      UpdaterTests.RunAll();
      Console.WriteLine("TUFReplay C# tests passed.");
      return 0;
    }
    catch (Exception exception)
    {
      Console.Error.WriteLine(exception);
      return 1;
    }
    finally
    {
      Directory.Delete(root, true);
    }
  }
}
