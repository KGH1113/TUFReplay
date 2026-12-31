using System;
using TUFReplay.Replay.NativeInput;
using TUFReplay.Replay.Playback;

namespace TUFReplay.Replay.NativeInput;

public sealed class ReplayNativeInputPlayer : IDisposable
{
  private readonly INativeInputFocusGuard _focusGuard;
  private readonly ReplayNativeInputPump _pump;
  private long _lastReportedEmitted;
  private bool _focusSuspended;
  private readonly long _lastInputTimeUs;
  private long _blockedThroughUs;

  internal ReplayNativeInputPlayer(
    ReplayInputScheduler scheduler,
    INativeInputEmitter emitter,
    INativeInputFocusGuard focusGuard
  )
  {
    _focusGuard = focusGuard ?? throw new System.ArgumentNullException(nameof(focusGuard));
    _pump = new ReplayNativeInputPump(scheduler, emitter, focusGuard as IWorkerForegroundCheck);
    _lastInputTimeUs = scheduler.LastInputTimeUs;
  }

  // The timeline can reach its end while suspended. Don't keep seeking on
  // every blocked frame just to advance the worker's completion counter.
  public bool Finished => _focusSuspended ? _blockedThroughUs >= _lastInputTimeUs : _pump.Finished;
  public ReplayNativeInputStats Stats => _pump.Snapshot;

  public void Reset()
  {
    _focusSuspended = false;
    _pump.Reset();
    _lastReportedEmitted = _pump.Snapshot.Emitted;
  }

  public void ResetTo(long nowUs, double timelineRate)
  {
    bool focusReady = CanEmit(out _);
    _focusSuspended = !focusReady;
    _blockedThroughUs = nowUs;
    _pump.ResetTo(nowUs, timelineRate, focusReady);
    _lastReportedEmitted = _pump.Snapshot.Emitted;
  }

  public void ResetTo(ReplayPlaybackSnapshot snapshot) => ResetTo(snapshot.TimelineTimeUs, snapshot.TimelineRate);

  public int Tick(long nowUs, double timelineRate)
  {
    if (!CheckPlaybackFocus(nowUs))
      return 0;
    _focusSuspended = false;
    _pump.Synchronize(nowUs, timelineRate, true);
    ReplayNativeInputStats stats = _pump.Snapshot;
    long emitted = Math.Max(0L, stats.Emitted - _lastReportedEmitted);
    _lastReportedEmitted = stats.Emitted;
    return emitted > int.MaxValue ? int.MaxValue : (int)emitted;
  }

  public int Tick(ReplayPlaybackSnapshot snapshot) => Tick(snapshot.TimelineTimeUs, snapshot.TimelineRate);

  public bool CanEmit(out string reason) => _focusGuard.IsStable(out reason);

  internal bool CheckPlaybackFocus(long nowUs)
  {
    if (CanEmit(out _))
      return true;
    SuspendOnce(nowUs);
    return false;
  }

  internal void SuspendForFocus()
  {
    // A quick focus out/in can occur between Unity updates.
    if (_focusGuard is StableNativeInputFocusGuard guard)
      guard.InvalidateStability();
    if (!_focusSuspended)
      SuspendOnce(long.MinValue);
  }

  private void SuspendOnce(long nowUs)
  {
    _blockedThroughUs = nowUs;
    if (_focusSuspended)
      return;
    _focusSuspended = true;
    // Synchronize(false) releases only our held keys. The next focused
    // heartbeat restores the state at its timestamp, skipping the gap.
    _pump.Synchronize(nowUs, 1d, false);
  }

  public void SkipTo(long nowUs)
  {
    if (CheckPlaybackFocus(nowUs))
    {
      _focusSuspended = false;
      _pump.SuspendAt(nowUs);
    }
  }

  public string DescribeFocus()
  {
    return _focusGuard.Describe();
  }

  public void ReleaseAll()
  {
    _focusSuspended = false;
    _pump.ReleaseAll();
  }

  public void Dispose()
  {
    _pump.Dispose();
  }
}
