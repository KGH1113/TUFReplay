using System;
using TUFReplay.Composition;
using TUFReplay.Recording.Input;
using TUFReplay.Shared.Timing;
using TUFReplay.Webcam.Models;
using TUFReplay.Webcam.Recording;
using TUFReplay.Webcam.Repositories;
using TUFReplay.Webcam.Timing;

namespace TUFReplay.Recording.Sessions;

public partial class RecordingFeature
{
  private bool _webcamCaptureStarted;
  private WebcamCaptureTimeline _webcamTimeline;
  private PendingWebcamDisposition _pendingEditorWebcamRecording;

  private void StartWebcamRun()
  {
    long startTicks = RecordInputTracker.CaptureStartTimestampTicks;
    if (_calibrationRun || _currentRun == null || _webcamCaptureStarted || !Session.IsCapturingInput || startTicks <= 0)
      return;
    _webcamCaptureStarted = FeatureRegistry.WebcamRecording?.BeginRun(_currentRun.Id, startTicks) == true;
    if (_webcamCaptureStarted)
      _webcamTimeline = new WebcamCaptureTimeline();
  }

  private void ObserveWebcamTimeline(long ticks, long timeUs, double rate)
  {
    if (_webcamCaptureStarted)
      _webcamTimeline.Observe(new CaptureTimelineAnchor(ticks, timeUs, rate));
  }

  private void EndWebcamRun(bool persist, Action<WebcamRecording> completed = null)
  {
    if (!_webcamCaptureStarted)
    {
      completed?.Invoke(null);
      return;
    }
    _webcamCaptureStarted = false;
    WebcamCaptureTimeline timeline = _webcamTimeline;
    _webcamTimeline = null;
    if (timeline != null && Session.CaptureBoundary(timeline.First.HasValue) is CaptureTimelineAnchor end)
      timeline.Finish(end);
    var camera = FeatureRegistry.WebcamRecording;
    var pending =
      completed == null
        ? new PendingWebcamDisposition(
          (recording, keep) => CompleteWebcamDisposition(recording, keep, camera),
          RunPersistence
        )
        : null;
    pending?.CompleteDisposition(persist);
    camera?.EndRun(
      timeline,
      recording =>
      {
        if (completed != null)
          completed(recording);
        else
          pending.CompleteCapture(recording);
      }
    );
  }

  private void QueueEditorWebcamRecording()
  {
    var camera = FeatureRegistry.WebcamRecording;
    var pending = new PendingWebcamDisposition(
      (recording, keep) => CompleteWebcamDisposition(recording, keep, camera),
      RunPersistence
    );
    _pendingEditorWebcamRecording = pending;
    EndWebcamRun(false, pending.CompleteCapture);
  }

  private static void CompleteWebcamDisposition(WebcamRecording recording, bool persist, WebcamRecordingFeature camera)
  {
    if (persist && camera != null)
      camera.Persist(recording);
    else
      WebcamRecordingStore.Discard(recording);
  }
}
