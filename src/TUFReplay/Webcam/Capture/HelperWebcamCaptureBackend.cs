using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TUFReplay.Shared.Capture;
using TUFReplay.Webcam.Models;
using TUFReplay.Webcam.Repositories;

namespace TUFReplay.Webcam.Capture;

internal sealed class HelperWebcamCaptureBackend : IWebcamCaptureBackend
{
  private readonly CaptureHelperConnection _helper = new CaptureHelperConnection();
  private WebcamRecording _run;
  private string _directory;
  private long _standbyLimit;
  private long _prepareLimit;
  private CaptureHostClock _clock;
  private WebcamCaptureProfile _profile;
  public CameraPreviewBuffer Preview { get; private set; }
  public (double Actual, double Target)? ReducedFrameRate => null;

  public Task<List<WebcamDevice>> ListDevicesAsync()
  {
    var devices = new List<WebcamDevice>();
    foreach (JToken item in _helper.Send(new JObject { ["command"] = "cameraDevices" })["devices"] ?? new JArray())
      devices.Add(new WebcamDevice { Id = (string)item["id"], Name = (string)item["name"] });
    return Task.FromResult(devices);
  }

  public Task ArmAsync(string deviceId, WebcamCaptureProfile profile, string recordingDirectory = null)
  {
    Preview?.Dispose();
    Preview = new CameraPreviewBuffer(CameraPreviewBuffer.MaxWidth, CameraPreviewBuffer.MaxHeight);
    _helper.Send(
      new JObject
      {
        ["command"] = "cameraArm",
        ["deviceId"] = deviceId,
        ["width"] = profile.Width,
        ["height"] = profile.Height,
        ["frameRate"] = profile.FrameRate,
        ["bitRate"] = profile.BitRate,
        ["ffmpeg"] = TUFReplay.Shared.Media.FfmpegInstallCoordinator.Status().Path,
        ["previewPath"] = Preview.Path,
        ["recordingDirectory"] = recordingDirectory,
      }
    );
    _profile = profile;
    _directory = recordingDirectory;
    _prepareLimit = 0;
    _standbyLimit = 0;
    return Task.CompletedTask;
  }

  public Task BeginAsync(string runId, string path, long maxBytes, long startTimestampTicks = 0)
  {
    if (_standbyLimit != 0 && _standbyLimit != maxBytes)
      ReleaseEncoderAsync();
    _standbyLimit = 0;
    _clock = CaptureHostClock.CaptureSystemClock();
    _helper.Send(
      new JObject
      {
        ["command"] = "cameraBegin",
        ["runId"] = runId,
        ["path"] = path,
        ["maxBytes"] = maxBytes,
        ["startHostTimeNs"] =
          startTimestampTicks > 0 ? (JToken)_clock.ToHostNanoseconds(startTimestampTicks) : JValue.CreateNull(),
      }
    );
    _run = new WebcamRecording
    {
      RunId = runId,
      FilePath = path,
      Width = _profile.Width,
      Height = _profile.Height,
      FrameRate = _profile.FrameRate,
    };
    return Task.CompletedTask;
  }

  public Task KeepEncoderReadyAsync(long maxBytes) => Task.CompletedTask;

  public Task ReleaseEncoderAsync() => Task.CompletedTask;

  public Task<WebcamRecording> EndAsync()
  {
    WebcamRecording recording = _run;
    _run = null;
    if (recording == null)
      return Task.FromResult<WebcamRecording>(null);
    try
    {
      JObject response = _helper.Send(new JObject { ["command"] = "cameraEnd" });
      ulong firstHostNs = (ulong?)response["firstFrameHostTimeNs"] ?? 0;
      recording.DurationUs = (long?)response["durationUs"] ?? 0;
      if (firstHostNs == 0 || recording.DurationUs <= 0)
        throw new IOException("The camera did not deliver any frames. Check that another app is not using it.");
      recording.CaptureStartTimestampTicks = _clock.ToStopwatchTicks(firstHostNs);
      recording.DeviceId = (string)response["deviceId"];
      recording.SizeLimited = (bool?)response["sizeLimited"] ?? false;
      recording.Width = (int?)response["width"] ?? recording.Width;
      recording.Height = (int?)response["height"] ?? recording.Height;
      if (_prepareLimit > 0)
      {
        try
        {
          KeepEncoderReadyAsync(_prepareLimit);
        }
        catch (Exception e)
        {
          Main.Instance?.Log("[Webcam] Encoder preparation failed. " + e.Message);
        }
      }
      return Task.FromResult(recording);
    }
    catch
    {
      WebcamRecordingStore.Discard(recording);
      throw;
    }
  }

  public Task DisarmAsync()
  {
    _helper.Send(new JObject { ["command"] = "cameraDisarm" });
    Preview?.Dispose();
    Preview = null;
    WebcamRecordingStore.Discard(_run);
    _run = null;
    return Task.CompletedTask;
  }

  public void Dispose()
  {
    _helper.Dispose();
    Preview?.Dispose();
    Preview = null;
  }
}
