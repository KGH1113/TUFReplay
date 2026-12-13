using System;
using System.Globalization;
using TUFReplay.Replay.Playback;
using TUFReplay.Replay.Rendering.Webcam;
using TUFReplay.Replay.Timeline;
using TUFReplay.Shared.Settings;
using TUFReplay.Webcam.Models;
using TUFReplay.Webcam.Repositories;
using TUFReplay.Webcam.Timing;
using UnityEngine;

namespace TUFReplay.Webcam.Playback;

/// <summary>
/// Plays the camera of a replay through FFmpeg into a texture. Unity's Linux player decodes only
/// VP8, so its VideoPlayer cannot open the H.264 recordings. FFmpeg decodes ahead on its own
/// threads at most at overlay size; a game frame only copies the newest decoded image into the
/// texture, and never waits for FFmpeg.
/// </summary>
public sealed class FfmpegWebcamReplayPlayer : IReplayWebcamPlayer
{
  // The overlay rarely covers more than a quarter of the screen; decoding larger costs CPU and
  // upload time for detail nobody sees.
  private const int MaxWidth = 960;
  private const int MaxHeight = 540;

  private readonly WebcamRecordingLease _lease;
  private readonly string _ffmpeg;
  private readonly CameraFrameSize _size;
  private readonly GameObject _object;
  private readonly WebcamReplayOverlay _overlay;
  private readonly Texture2D _texture;
  private WebcamFrameDecoder _decoder;
  private bool _disposed;
  private bool _failed;

  public FfmpegWebcamReplayPlayer(WebcamRecordingLease lease, string ffmpeg)
  {
    _lease = lease ?? throw new ArgumentNullException(nameof(lease));
    _ffmpeg = ffmpeg ?? throw new ArgumentNullException(nameof(ffmpeg));
    WebcamRecording recording = lease.Recording;
    _size = CameraFrameSize.Fit(recording.Width, recording.Height, MaxWidth, MaxHeight);
    _object = new GameObject("TUFReplay.WebcamReplay");
    try
    {
      UnityEngine.Object.DontDestroyOnLoad(_object);
      _texture = new Texture2D(_size.Width, _size.Height, TextureFormat.RGBA32, false)
      {
        name = "TUFReplay webcam replay",
        wrapMode = TextureWrapMode.Clamp,
        filterMode = FilterMode.Bilinear,
      };
      _overlay = _object.AddComponent<WebcamReplayOverlay>();
      _overlay.InitializePreview(_texture, recording.Width / (double)recording.Height);
      _overlay.ShowFrame = false;
    }
    catch
    {
      if (_texture != null)
        UnityEngine.Object.Destroy(_texture);
      UnityEngine.Object.Destroy(_object);
      throw;
    }
  }

  public void Tick(ReplayPlaybackSnapshot snapshot)
  {
    if (_disposed || _failed)
      return;
    TUFReplaySetting settings = TUFReplaySettingStore.Current;
    WebcamRecording recording = _lease.Recording;
    double target = WebcamPlaybackClock.ToVideoSeconds(snapshot, recording, settings.WebcamOffsetMs);
    bool before = target < 0;
    bool after = target >= recording.DurationUs / 1_000_000d;
    if (!settings.WebcamPlaybackVisible || after)
    {
      _overlay.ShowFrame = false;
      StopDecoder();
      return;
    }

    double lastFrame = Math.Max(0, recording.DurationUs / 1_000_000d - 1d / recording.FrameRate);
    double targetUs = Math.Max(0, Math.Min(target, lastFrame)) * 1_000_000d;
    _decoder ??= new WebcamFrameDecoder(
      _ffmpeg,
      recording.FilePath,
      // Unity textures start at the bottom row; FFmpeg writes the top row first.
      "scale="
        + _size.Width.ToString(CultureInfo.InvariantCulture)
        + ":"
        + _size.Height.ToString(CultureInfo.InvariantCulture)
        + ":flags=bilinear,vflip",
      _size.Width,
      _size.Height,
      stopInBackground: true
    );
    if (_decoder.TryAdvance(targetUs) && _decoder.Current != null)
    {
      _texture.LoadRawTextureData(_decoder.Current);
      _texture.Apply(false, false);
    }
    // After a seek the old image stays in the texture until the new position decodes.
    bool hasFrame = _decoder.Current != null;
    if (!hasFrame && _decoder.Failure != null)
    {
      Fail(_decoder.Failure);
      return;
    }
    _overlay.ShowFrame = hasFrame && !before;
  }

  public void ResetTo(ReplayPlaybackSnapshot snapshot) => Tick(snapshot);

  public void Stop()
  {
    if (_disposed)
      return;
    _overlay.ShowFrame = false;
    StopDecoder();
  }

  public void Dispose()
  {
    if (_disposed)
      return;
    _disposed = true;
    StopDecoder();
    UnityEngine.Object.Destroy(_object);
    UnityEngine.Object.Destroy(_texture);
    _lease.Dispose();
  }

  private void StopDecoder()
  {
    _decoder?.Dispose();
    _decoder = null;
  }

  private void Fail(string message)
  {
    _failed = true;
    _overlay.ShowFrame = false;
    StopDecoder();
    Main.Instance?.Log("[Replay/Camera] Video unavailable. error=" + message);
    ReplayTimelineHud.ShowNotificationToast(
      "Camera video unavailable",
      "The video could not be played. The replay will continue. Check that FFmpeg is installed in Downloads."
    );
  }
}
