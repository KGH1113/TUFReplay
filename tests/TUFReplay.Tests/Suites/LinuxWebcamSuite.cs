using System.Diagnostics;
using System.Runtime.InteropServices;
using TUFReplay.Webcam.Capture;
using TUFReplay.Webcam.Models;
using static TestFixture;

// Linux records the camera through FFmpeg's v4l2 input, with modes read from the kernel. The
// argument and ordering tests run everywhere. On Linux, TUFREPLAY_TEST_V4L2_DEVICE names a
// v4l2loopback device to record from: the suite feeds it a test pattern itself. Load the module
// with exclusive_caps=0: with exclusive_caps=1, v4l2loopback 0.12.x accepts FFmpeg as a writer
// only once, because FFmpeg writes without VIDIOC_STREAMON and the device never becomes
// writable again until the module is reloaded.
internal static class LinuxWebcamSuite
{
  internal static void RunAll(string root, bool requireDevice = false)
  {
    V4l2ModesRequestTheirFormatThroughInputFormat();
    InputsNameTheirDevice();
    V4l2ModesAreTriedLikeDirectShowModes();
    if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
      return;
    ListsOnlyCaptureDevices();
    string device = Environment.GetEnvironmentVariable("TUFREPLAY_TEST_V4L2_DEVICE");
    if (string.IsNullOrEmpty(device))
    {
      Assert(!requireDevice, "Set TUFREPLAY_TEST_V4L2_DEVICE to a v4l2loopback device to test camera recording.");
      Console.WriteLine("SKIP Linux camera recording: set TUFREPLAY_TEST_V4L2_DEVICE to a v4l2loopback device");
      return;
    }
    RecordsFromAV4l2Camera(root, device);
  }

  private static void V4l2ModesRequestTheirFormatThroughInputFormat()
  {
    var mjpeg = new FfmpegCameraMode(
      1280,
      720,
      FfmpegCameraFrameRate.Create(30),
      "mjpeg",
      true,
      FfmpegCameraInputKind.V4l2
    );
    var raw = new FfmpegCameraMode(
      640,
      480,
      FfmpegCameraFrameRate.Create(30),
      "yuyv422",
      false,
      FfmpegCameraInputKind.V4l2
    );
    Assert(
      mjpeg
        .InputArguments()
        .SequenceEqual(new[] { "-video_size", "1280x720", "-framerate", "30:1", "-input_format", "mjpeg" }),
      "A V4L2 MJPEG mode did not ask for -input_format mjpeg: " + string.Join(" ", mjpeg.InputArguments())
    );
    Assert(
      raw.InputArguments().Contains("-input_format") && raw.InputArguments().Contains("yuyv422"),
      "A raw V4L2 mode did not ask for its pixel format through -input_format."
    );
    var directShow = new FfmpegCameraMode(1280, 720, 30, "mjpeg", true);
    Assert(directShow.InputArguments().Contains("-vcodec"), "DirectShow modes changed their format option.");
    Console.WriteLine("PASS V4L2 modes name their format with -input_format");
  }

  private static void InputsNameTheirDevice()
  {
    var mode = new FfmpegCameraMode(
      640,
      480,
      FfmpegCameraFrameRate.Create(30),
      "mjpeg",
      true,
      FfmpegCameraInputKind.V4l2
    );
    string[] v4l2 = new V4l2CameraInput().InputArguments("/dev/v4l/by-id/usb-camera-video-index0", mode).ToArray();
    Assert(
      v4l2.Take(4).SequenceEqual(new[] { "-f", "v4l2", "-threads", "2" })
        && v4l2[^2] == "-i"
        && v4l2[^1] == "/dev/v4l/by-id/usb-camera-video-index0",
      "The v4l2 input did not open the device by its path: " + string.Join(" ", v4l2)
    );
    string[] fallback = new V4l2CameraInput().InputArguments("/dev/video0", null).ToArray();
    Assert(
      fallback.SequenceEqual(new[] { "-f", "v4l2", "-threads", "2", "-i", "/dev/video0" }),
      "The device default sent mode options: " + string.Join(" ", fallback)
    );
    string[] directShow = new DirectShowCameraInput().InputArguments("@device_pnp_1", null).ToArray();
    Assert(
      directShow.SequenceEqual(
        new[] { "-f", "dshow", "-rtbufsize", "32M", "-threads", "2", "-i", "video=@device_pnp_1" }
      ),
      "The DirectShow input changed: " + string.Join(" ", directShow)
    );
    Console.WriteLine("PASS each camera input opens its device in its own syntax");
  }

  private static void V4l2ModesAreTriedLikeDirectShowModes()
  {
    WebcamCaptureProfile profile = WebcamCaptureProfile.ForQuality("standard");
    FfmpegCameraMode Mode(int width, int height, double rate, string format, bool compressed) =>
      new FfmpegCameraMode(
        width,
        height,
        FfmpegCameraFrameRate.Create(rate),
        format,
        compressed,
        FfmpegCameraInputKind.V4l2
      );
    IReadOnlyList<FfmpegCameraMode> modes = FfmpegCameraModes.Order(
      new[]
      {
        Mode(1280, 720, 10, "yuyv422", false),
        Mode(640, 480, 30, "yuyv422", false),
        Mode(1280, 720, 15, "mjpeg", true),
        Mode(1280, 720, 30, "mjpeg", true),
        Mode(1280, 720, 30, "mjpeg", true),
      },
      profile
    );
    Assert(modes.Count == 4, "Duplicate V4L2 modes were kept.");
    Assert(
      modes[0].Width == 1280 && modes[0].FrameRate >= 29.9 && modes[0].Format == "mjpeg",
      "The 720p30 MJPEG mode was not tried first: " + modes[0]
    );
    List<FfmpegCameraMode> attempts = FfmpegCameraModes.BuildAttempts(modes, profile).ToList();
    Assert(attempts.Contains(null), "The device default was not tried among the attempts.");
    Assert(
      attempts.IndexOf(null) > attempts.IndexOf(modes[0]) && attempts.Last() != null,
      "Slow modes were not kept after the device default."
    );
    Console.WriteLine("PASS V4L2 modes are tried in the order DirectShow modes are");
  }

  private static void ListsOnlyCaptureDevices()
  {
    List<WebcamDevice> devices = V4l2CameraDevices.List(out int denied);
    Assert(denied == 0, "The test host may not open its cameras; add it to the video group.");
    foreach (WebcamDevice device in devices)
    {
      Assert(device.Id.StartsWith("/dev/", StringComparison.Ordinal), "A camera id is not a device path: " + device.Id);
      Assert(!string.IsNullOrWhiteSpace(device.Name), "A camera has no name: " + device.Id);
    }
    Console.WriteLine("PASS V4L2 lists " + devices.Count + " capture device(s)");
  }

  private static void RecordsFromAV4l2Camera(string root, string device)
  {
    string ffmpeg = FfmpegCameraRecordingSuite.FindFfmpeg();
    Assert(ffmpeg != null, "Set TUFREPLAY_TEST_FFMPEG to record from the V4L2 test camera.");
    Assert(SyntheticCameraCapture.IsAvailable, "Set TUFREPLAY_CAMERA_NATIVE_LIBRARY to the Linux camera relay.");
    // The device sends frames only while something writes to it.
    using Process feeder = FfmpegCameraProcess.Create(
      ffmpeg,
      new[]
      {
        "-hide_banner",
        "-loglevel",
        "error",
        "-re",
        "-f",
        "lavfi",
        "-i",
        "testsrc2=size=640x480:rate=30",
        "-pix_fmt",
        "yuyv422",
        "-f",
        "v4l2",
        device,
      }
    );
    Assert(feeder.Start(), "FFmpeg did not start to feed the test camera.");
    feeder.StandardInput.Close();
    try
    {
      Thread.Sleep(1500);
      // Read the feeder's errors only once it has exited: reading them sooner waits for its end.
      if (feeder.HasExited)
        throw new InvalidOperationException("The test camera feeder stopped: " + feeder.StandardError.ReadToEnd());
      List<WebcamDevice> devices = V4l2CameraDevices.List(out _);
      string resolved = Path.GetFullPath(device);
      WebcamDevice camera = devices.FirstOrDefault(item =>
        item.Id == device || item.Id == resolved || Path.GetFullPath(item.Id) == resolved
      );
      Assert(camera != null, "V4L2 did not list the test camera " + device + ".");
      List<FfmpegCameraMode> modes = V4l2CameraDevices.ListModes(camera.Id);
      Assert(
        modes.Any(mode => mode.Width == 640 && mode.Height == 480 && mode.Format == "yuyv422"),
        "V4L2 did not list the test camera's 640x480 YUYV mode: " + string.Join("; ", modes)
      );

      WebcamCaptureProfile profile = WebcamCaptureProfile.ForQuality("compact");
      string directory = Path.Combine(root, "linux camera");
      Directory.CreateDirectory(directory);
      using var backend = new FfmpegWebcamCaptureBackend(ffmpeg, new V4l2CameraInput());
      backend.ArmAsync(camera.Id, profile, directory).GetAwaiter().GetResult();
      var waited = Stopwatch.StartNew();
      while (backend.Preview?.HasFrame != true && waited.Elapsed < TimeSpan.FromSeconds(10))
        Thread.Sleep(25);
      Assert(backend.Preview?.HasFrame == true, "The V4L2 camera sent no preview frame.");

      string path = Path.Combine(directory, "run.mp4");
      backend.BeginAsync("linux-run", path, 64L * 1024 * 1024, Stopwatch.GetTimestamp()).GetAwaiter().GetResult();
      Thread.Sleep(2000);
      WebcamRecording recording = backend.EndAsync().GetAwaiter().GetResult();
      backend.DisarmAsync().GetAwaiter().GetResult();
      Assert(recording != null && File.Exists(recording.FilePath), "The V4L2 camera produced no recording.");
      Assert(
        recording.DurationUs > 1_500_000 && recording.DurationUs < 3_000_000,
        "The 2 s recording lasted " + recording.DurationUs + " us."
      );
      Assert(recording.Width == 640 && recording.Height == 480, "The recording is not 640x480.");
      Console.WriteLine(
        "PASS a V4L2 camera records through FFmpeg and the Linux relay ("
          + recording.DurationUs / 1000
          + " ms, "
          + recording.FrameRate
          + " fps)"
      );
    }
    finally
    {
      try
      {
        if (!feeder.HasExited)
          feeder.Kill();
      }
      catch (InvalidOperationException) { }
    }
  }
}
