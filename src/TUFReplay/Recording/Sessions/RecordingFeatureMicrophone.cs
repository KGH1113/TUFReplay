using System;
using TUFReplay.Composition;
using TUFReplay.Microphone.Models;
using TUFReplay.Microphone.Recording;
using TUFReplay.Microphone.Timing;
using TUFReplay.Recording.Microphone;
using TUFReplay.Shared.Timing;
using TUFReplay.Webcam.Recording;

namespace TUFReplay.Recording.Sessions;

public partial class RecordingFeature
{
  private void EndMicrophoneRun(Action<CapturedMicrophoneRecording> completed, bool persistWebcam = false)
  {
    EndWebcamRun(persistWebcam);
    if (!_microphoneCaptureStarted)
    {
      completed?.Invoke(null);
      return;
    }
    MicrophoneCaptureTimeline timeline = _microphoneTimeline;
    if (timeline != null && Session.CaptureBoundary(timeline.HasAnchor) is CaptureTimelineAnchor end)
      timeline.Finish(end);
    bool frozenStart = Session.GameplayStartedFrozen;
    bool calibration = _calibrationRun;
    _microphoneCaptureStarted = false;
    _microphoneTimeline = null;

    if (FeatureRegistry.MicrophoneRecording == null)
    {
      completed?.Invoke(null);
      return;
    }
    // The detached timeline receives no more observations, so the finalization
    // thread can read it.
    FeatureRegistry.MicrophoneRecording.EndRun(recording =>
    {
      if (recording != null && !TryAlignMicrophoneRecording(recording, timeline, frozenStart))
      {
        // Calibration requires exact timing. For a saved run, retain the WAV
        // in the existing offset-only format if no clock could be recovered.
        if (calibration)
        {
          FeatureRegistry.MicrophoneRecording?.Discard(recording);
          completed?.Invoke(null);
          return;
        }
        recording.Timeline = null;
      }
      completed?.Invoke(recording);
    });
  }

  private static bool TryAlignMicrophoneRecording(
    CapturedMicrophoneRecording recording,
    MicrophoneCaptureTimeline timeline,
    bool frozenStart
  )
  {
    if (timeline == null || !timeline.HasAnchor || recording.CaptureStartTimestampTicks <= 0)
    {
      Main.Instance?.Log("[Recording/Microphone] No capture timeline anchor. runId=" + recording.RunId);
      return false;
    }

    try
    {
      recording.Timeline = timeline.Build(recording.CaptureStartTimestampTicks, frozenStart);
      recording.CaptureStartOffsetUs = MicrophoneCaptureTimeline.ToCaptureStartOffsetUs(recording.Timeline);
    }
    catch (Exception exception) when (exception is InvalidOperationException || exception is OverflowException)
    {
      Main.Instance?.Log(
        "[Recording/Microphone] Invalid capture timeline. runId=" + recording.RunId + " error=" + exception.Message
      );
      return false;
    }

    return true;
  }

  private void StartMicrophoneRun()
  {
    if (_currentRun == null || _microphoneCaptureStarted)
      return;

    _microphoneCaptureStarted = FeatureRegistry.MicrophoneRecording?.BeginRun(_currentRun.Id) == true;
    _microphoneTimeline = _microphoneCaptureStarted ? new MicrophoneCaptureTimeline() : null;
  }

  // Called only after a fresh, advancing conductor update. Reuse the exact pair
  // used to map native input; reading songposition in PlayerControl_Update can
  // pair a stale position with a later frame, especially on frozen-start release.
  internal void ObserveCaptureTimelines()
  {
    if (!_webcamCaptureStarted && _microphoneTimeline == null)
      return;
    if (!Session.TryGetInputTimelineAnchor(out long captureTicks, out long timelineUs, out double rate))
      return;
    ObserveWebcamTimeline(captureTicks, timelineUs, rate);
    _microphoneTimeline?.Observe(captureTicks, timelineUs, rate);
  }

  private void QueueEditorRecording()
  {
    DiscardPendingEditorRecording();
    QueueEditorWebcamRecording();
    var pending = new PendingMicrophoneDisposition(RecordingMicrophoneDisposition.Complete);
    _pendingEditorRecording = pending;
    EndMicrophoneRun(pending.CompleteCapture);
  }

  private void DiscardPendingEditorRecording()
  {
    PendingWebcamDisposition webcam = _pendingEditorWebcamRecording;
    _pendingEditorWebcamRecording = null;
    webcam?.CompleteDisposition(persist: false);
    PendingMicrophoneDisposition recording = _pendingEditorRecording;
    _pendingEditorRecording = null;
    recording?.CompleteDisposition(persist: false);
  }
}
