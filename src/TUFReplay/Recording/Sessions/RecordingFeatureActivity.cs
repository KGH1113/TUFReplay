using TUFReplay.Activity.Models;
using TUFReplay.Activity.Tracking;
using TUFReplay.Composition;
using TUFReplay.ModApi.Models;
using TUFReplay.ModApi.Recording;
using TUFReplay.Recording.Activity;
using TUFReplay.Replay.Models;

namespace TUFReplay.Recording.Sessions;

public partial class RecordingFeature
{
  private bool PrepareActivityRun(int levelTileCount)
  {
    if (!Session.IsRecording)
      return false;
    if (_currentRun != null)
      return true;

    if (!_calibrationRun && !OpenActivityLevel(levelTileCount))
      return false;

    int startTile = RecordingSession.GetCurrentTile();
    _currentRun = _calibrationRun
      ? CalibrationRunDraftFactory.Create(Session.Data, startTile, levelTileCount)
      : _activity.CreateRunDraft(Session.Data, startTile, levelTileCount);
    // Other mods save their state as the run starts, before its first recorded input, and
    // add events on the run's timeline until it is saved.
    if (_currentRun != null && !_calibrationRun)
      _runStates = RunStateCapture.Begin(_currentRun.Id, Session.CurrentModEventTimeUs);
    return _currentRun != null;
  }

  private CapturedRunStates CloseRunStates()
  {
    RunStateCapture capture = _runStates;
    _runStates = null;
    return capture?.Close();
  }

  private void DiscardRunStates()
  {
    _runStates?.Discard();
    _runStates = null;
  }

  private bool OpenActivityLevel(int levelTileCount)
  {
    string levelPath = CanonicalLevelPath();
    if (levelPath == null)
      return false;

    if (_activity.OpenLevel(levelPath, Session.TufLevelId, levelTileCount, _gameplayHashes))
      return true;

    Main.Instance.Log("[Recording] Activity database is busy; recording will retry when gameplay starts.");
    return false;
  }

  private RunRecord CompleteCalibrationRun(string result, int? lastTile)
  {
    if (_currentRun == null || _runSaved)
      return null;
    _runSaved = true;
    return Session.CompleteRunRecord(_currentRun, lastTile, result);
  }

  // Asks for the end save once the run is cleared or failed. Inside scrPlayer.Hit it waits for
  // OnHitPostfixCompleted, after that hit's judgment and any overload judgment are counted.
  private void RequestEndSave(bool hitInProgress)
  {
    if (hitInProgress)
      _endSavePending = true;
    else
      SaveEndedRun();
  }

  // Saves the run as it is the moment it is cleared or failed, so leaving its screen any way at
  // all keeps it. SaveActivityRun completes this row when the screen ends.
  private void SaveEndedRun()
  {
    _endSavePending = false;
    if (_endSaveAttempted || _runSaved || _calibrationRun || _currentRun == null || !Session.IsRecording)
      return;
    _endSaveAttempted = true;

    string result = _clearReached ? "cleared" : "failed";
    int lastTile = _clearReached ? RecordingSession.GetLevelTileCount() : Session.GetLastReachedTile();
    RunRecord row = _currentRun.Copy();
    RecordedRunPayload ended = Session.SnapshotEndedRun(row, lastTile, result);
    if (ended == null)
      return;
    // A run not worth saving yet is decided, and logged, with the whole run when its screen ends.
    if (SkipReason(row, ended, result) != null)
      return;

    row.RunStates = _runStates?.Snapshot();
    var microphone = FeatureRegistry.MicrophoneRecording;
    _endedRun = _activity.SaveEndedRun(row, ended, () => microphone?.NotifyRunPersisted(row.Id));
    _runPersistence = _endedRun.Saved;
    Main.Instance?.Log(
      "[Recording] Queued run as it ended. result="
        + result
        + ", startTile="
        + row.StartTile
        + ", lastTile="
        + lastTile
        + ", inputs="
        + row.InputCount
        + ", hitContexts="
        + row.HitContextCount
    );
  }

  private bool SaveActivityRun(string result, int? lastTile)
  {
    if (_runSaved)
      return false;
    if (_currentRun == null)
      return false;

    _endSavePending = false;
    RunRecord run = _currentRun;
    var completed = Session.CompleteRunPayload(run, lastTile, result);
    _runSaved = true;
    CapturedRunStates runStates = CloseRunStates();
    RecordingActivityTracker.EndedRunWrite ended = _endedRun;
    _endedRun = null;

    // A run saved as it ended is only completed here.
    string skipped = ended == null ? SkipReason(run, completed, result) : null;
    if (skipped != null)
    {
      Main.Instance?.Log("[Recording] Skipped activity run " + skipped);
      return false;
    }

    run.RunStates = runStates;
    var microphone = FeatureRegistry.MicrophoneRecording;
    _runPersistence = _activity.FinishRun(
      run,
      completed,
      ended,
      () => microphone?.NotifyRunPersisted(run.Id),
      exception =>
      {
        microphone?.NotifyRunPersistenceFailed(run.Id);
        Main.Instance?.Log("[Recording] Activity save failed. runId=" + run.Id + ", error=" + exception.Message);
      }
    );

    Main.Instance?.Log(
      (ended != null ? "[Recording] Queued the rest of the run. result=" : "[Recording] Queued activity run. result=")
        + result
        + ", startTile="
        + run.StartTile
        + ", lastTile="
        + (run.LastTile.HasValue ? run.LastTile.Value.ToString() : "null")
        + ", inputs="
        + run.InputCount
        + ", hitContexts="
        + run.HitContextCount
    );
    return true;
  }

  // Why a run is not worth saving, or null.
  private static string SkipReason(RunRecord run, RecordedRunPayload payload, string result)
  {
    if (run.InputCount <= 0 && payload.GetInputFailureReason() == null)
      return "without native input. result=" + result;
    if (!run.LastTile.HasValue || run.LastTile.Value <= run.StartTile)
      return "without forward progress. result="
        + result
        + ", startTile="
        + run.StartTile
        + ", lastTile="
        + (run.LastTile.HasValue ? run.LastTile.Value.ToString() : "null");
    return null;
  }
}
