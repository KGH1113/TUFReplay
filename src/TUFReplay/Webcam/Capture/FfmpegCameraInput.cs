using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using TUFReplay.Webcam.Models;

namespace TUFReplay.Webcam.Capture;

// The FFmpeg input a camera is read through: DirectShow on Windows, Video4Linux2 on Linux.
// Everything after the input (relay, preview, encoder) is the same on both.
internal interface IFfmpegCameraInput
{
  Task<List<WebcamDevice>> ListDevicesAsync(string executable);

  Task<IReadOnlyList<FfmpegCameraMode>> DiscoverModesAsync(
    string executable,
    string deviceId,
    WebcamCaptureProfile profile,
    Action<string> log
  );

  /// <summary>The input options and -i for the device, in a mode or the device's default.</summary>
  IEnumerable<string> InputArguments(string deviceId, FfmpegCameraMode mode);
}

internal static class FfmpegCameraInputs
{
  public static bool IsSupported =>
    RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || RuntimeInformation.IsOSPlatform(OSPlatform.Linux);

  public static IFfmpegCameraInput ForCurrentPlatform() =>
    RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? new V4l2CameraInput() : new DirectShowCameraInput();
}

internal sealed class DirectShowCameraInput : IFfmpegCameraInput
{
  public async Task<List<WebcamDevice>> ListDevicesAsync(string executable)
  {
    using var process = FfmpegCameraProcess.Create(
      executable,
      new[] { "-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy" }
    );
    var output = new List<string>();
    process.ErrorDataReceived += (_, args) =>
    {
      if (args.Data != null)
        lock (output)
          if (output.Count < 400)
            output.Add(args.Data);
    };
    if (!process.Start())
      throw new IOException(
        "TUFReplay's FFmpeg could not start. Retry installation in the game and check your security software."
      );
    process.BeginErrorReadLine();
    await Task.Run(() =>
    {
      if (!process.WaitForExit(10000))
      {
        process.Kill();
        throw new IOException("Camera discovery timed out. Reconnect the camera and try again.");
      }
      process.WaitForExit();
    });
    lock (output)
      return FfmpegCameraDevices.Parse(output);
  }

  public Task<IReadOnlyList<FfmpegCameraMode>> DiscoverModesAsync(
    string executable,
    string deviceId,
    WebcamCaptureProfile profile,
    Action<string> log
  ) => FfmpegCameraModes.DiscoverAsync(executable, deviceId, profile, log);

  public IEnumerable<string> InputArguments(string deviceId, FfmpegCameraMode mode)
  {
    var arguments = new List<string> { "-f", "dshow", "-rtbufsize", "32M", "-threads", "2" };
    if (mode != null)
      arguments.AddRange(mode.InputArguments());
    arguments.Add("-i");
    arguments.Add("video=" + deviceId);
    return arguments;
  }
}

internal sealed class V4l2CameraInput : IFfmpegCameraInput
{
  public Task<List<WebcamDevice>> ListDevicesAsync(string executable) =>
    Task.Run(() =>
    {
      List<WebcamDevice> devices = V4l2CameraDevices.List(out int denied);
      if (devices.Count == 0 && denied > 0)
        throw new IOException(V4l2CameraDevices.OpenFailure(Shared.Native.LinuxLibc.ErrorAccess));
      return devices;
    });

  public Task<IReadOnlyList<FfmpegCameraMode>> DiscoverModesAsync(
    string executable,
    string deviceId,
    WebcamCaptureProfile profile,
    Action<string> log
  ) => Task.Run(() => FfmpegCameraModes.Order(V4l2CameraDevices.ListModes(deviceId, log), profile));

  public IEnumerable<string> InputArguments(string deviceId, FfmpegCameraMode mode)
  {
    var arguments = new List<string> { "-f", "v4l2", "-threads", "2" };
    if (mode != null)
      arguments.AddRange(mode.InputArguments());
    arguments.Add("-i");
    arguments.Add(deviceId);
    return arguments;
  }
}
