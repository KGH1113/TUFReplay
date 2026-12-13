using System;
using System.Collections.Generic;
using DG.Tweening;
using HarmonyLib;

namespace TUFReplay.Replay.Seeking.Timeline;

// Records every DOTween tween created while a bake runs. The patches sit on DOTween's non-generic
// choke points: every tween is born in AddActiveTween, applied in Tween.DoGoto and ends in
// TweenManager.Despawn, which wipes its getter, setter and values, so they are copied before.
// DoGoto runs for every tween every frame, so the patches exist only while a bake runs.
internal static class TimelineRecorder
{
  private const string HarmonyId = "tufreplay.timeline.recorder";

  private static readonly Dictionary<Tween, TweenRecord> Live = new Dictionary<Tween, TweenRecord>();
  private static readonly List<Tween> Created = new List<Tween>();

  private static Harmony _harmony;
  private static List<TimelineRecord> _sink;
  private static double _pitch = 1d;
  private static int _nextSeq;
  private static bool _recording;

  // Off between the steps of a bake, when the game draws frames and other code may make tweens.
  private static bool _capturing;

  // Records still waiting for their tween's startup. DoGoto runs for every tween on every update,
  // so it returns at once while this is zero, as it is for almost the whole bake.
  private static int _uncaptured;

  // The song position the bake has reached. Records created or killed now are stamped with it.
  internal static double Clock;

  // True while DOTween runs its update for the bake; only then do tweens end on their own.
  private static bool _advancing;

  // The song position the running update brings the tweens to.
  private static double _advanceUntil = double.PositiveInfinity;

  // Moves every tween on by this much real time, up to the song position until (infinity when the
  // update runs past every effect). A tween ending on its own in it ends by until: its length is a
  // float, so a tween as long as the gap to the next effect would otherwise end a hair after that
  // effect and land after it, as when a timed filter ends where the next event switches it off.
  internal static void Advance(float seconds, double until)
  {
    _advancing = true;
    _advanceUntil = until;
    try
    {
      DOTweenInternals.Advance(seconds);
    }
    finally
    {
      _advancing = false;
      _advanceUntil = double.PositiveInfinity;
    }
  }

  internal static int NextSeq() => _nextSeq++;

  internal static void Begin(List<TimelineRecord> sink, double pitch)
  {
    _sink = sink;
    _pitch = pitch;
    _nextSeq = 0;
    _uncaptured = 0;
    Clock = 0d;
    Live.Clear();
    Created.Clear();
    Install();
    _recording = true;
    _capturing = true;
  }

  internal static void SetCapturing(bool capturing) => _capturing = capturing;

  // True while changes made now belong in the timeline.
  internal static bool Capturing => _recording && _capturing;

  internal static void Add(TimelineRecord record) => _sink?.Add(record);

  // Tweens still alive here never ended inside the bake; they keep their last applied position.
  internal static void End()
  {
    _recording = false;
    _capturing = false;
    try
    {
      foreach (KeyValuePair<Tween, TweenRecord> entry in Live)
        Finish(entry.Value, entry.Key, despawned: false);
    }
    finally
    {
      Live.Clear();
      Created.Clear();
      _sink = null;
      Uninstall();
    }
  }

  internal static void MarkCreated() => Created.Clear();

  // Reads the start values of the tweens an effect just created, at the effect's own time. Left
  // alone, they would read them at the next DOTween update, after older tweens moved on.
  // created, when given, gets the tweens still alive after the effect with their records, so the
  // bake can note where ADOFAI keeps them (TweenSlots).
  internal static void CaptureCreated(List<KeyValuePair<Tween, TweenRecord>> created = null)
  {
    for (int i = 0; i < Created.Count; i++)
    {
      Tween tween = Created[i];
      if (tween == null || !tween.active || !Live.TryGetValue(tween, out TweenRecord record))
        continue;
      if (!record.Captured)
      {
        if (!DOTweenInternals.StartupDone(tween) && DOTweenInternals.Delay(tween) <= 0f)
          tween.ForceInit();
        if (DOTweenInternals.StartupDone(tween))
          MarkCaptured(record, tween);
      }
      created?.Add(new KeyValuePair<Tween, TweenRecord>(tween, record));
    }
    Created.Clear();
  }

  private static void AfterAddActiveTween(Tween t)
  {
    if (!_recording || !_capturing || !(t is Tweener))
      return;
    TweenRecord record = TweenRecord.Create(t);
    if (record == null)
      return;
    record.Seq = NextSeq();
    Live[t] = record;
    Created.Add(t);
    _uncaptured++;
  }

  private static void AfterDoGoto(Tween t)
  {
    if (_uncaptured == 0 || !_recording || t == null || !Live.TryGetValue(t, out TweenRecord record) || record.Captured)
      return;
    if (DOTweenInternals.StartupDone(t))
      MarkCaptured(record, t);
  }

  private static void MarkCaptured(TweenRecord record, Tween tween)
  {
    record.Capture(tween);
    record.Start = Clock;
    _uncaptured--;
  }

  // A kill made from a callback inside DOTween's update only marks the tween; it is despawned later.
  private static void BeforeKill(Tween t)
  {
    if (
      _recording
      && t != null
      && t.active
      && Live.TryGetValue(t, out TweenRecord record)
      && double.IsNaN(record.KillRequest)
    )
      record.KillRequest = Clock;
  }

  private static void BeforeDespawn(Tween t)
  {
    if (!_recording || t == null || !Live.TryGetValue(t, out TweenRecord record))
      return;
    Live.Remove(t);
    Finish(record, t, despawned: true);
  }

  // A natural end is exact from the tween's own clock. A tween ended outside DOTween's update was
  // killed or completed by an effect (Kill, Complete, or DOTween.Kill(target), which bypasses the
  // Kill patch, as Flash does): it ends at the bake's clock, even when completing it jumped it to
  // its end value.
  private static void Finish(TweenRecord record, Tween tween, bool despawned)
  {
    if (!record.Captured)
    {
      // Killed before its first update without being completed: it never wrote anything.
      if (!DOTweenInternals.StartupDone(tween))
      {
        _uncaptured--;
        return;
      }
      MarkCaptured(record, tween);
    }
    if (record.IsNoOp)
      return;

    float whole = record.Duration * Math.Max(1, DOTweenInternals.Loops(tween));
    float elapsed = DOTweenInternals.IsComplete(tween)
      ? whole
      : tween.position + DOTweenInternals.CompletedLoops(tween) * record.Duration;
    record.FrozenElapsed = Math.Max(0f, Math.Min(elapsed, whole));
    double natural = record.Start + record.FrozenElapsed * _pitch;
    if (!double.IsNaN(record.KillRequest))
      record.End = record.KillRequest;
    else if (despawned && !_advancing && Clock < natural)
      record.End = Clock;
    else if (despawned && _advancing)
      record.End = Math.Min(natural, _advanceUntil);
    else
      record.End = natural;
    if (record.End < record.Start)
      record.End = record.Start;
    _sink.Add(record);
  }

  private static void Install()
  {
    _harmony ??= new Harmony(HarmonyId);
    Type manager = DOTweenInternals.TweenManagerType;
    Patch(AccessTools.Method(manager, "AddActiveTween"), postfix: nameof(AfterAddActiveTween));
    Patch(AccessTools.Method(typeof(Tween), "DoGoto"), postfix: nameof(AfterDoGoto));
    Patch(AccessTools.Method(manager, "Despawn"), prefix: nameof(BeforeDespawn));
    Patch(
      AccessTools.Method(typeof(TweenExtensions), nameof(TweenExtensions.Kill), new[] { typeof(Tween), typeof(bool) }),
      prefix: nameof(BeforeKill)
    );
    FloorOpacityWrites.Install(_harmony);
  }

  private static void Patch(System.Reflection.MethodBase target, string prefix = null, string postfix = null)
  {
    if (target == null)
      throw new MissingMethodException("DOTween method for the timeline recorder was not found.");
    _harmony.Patch(
      target,
      prefix: prefix == null ? null : new HarmonyMethod(typeof(TimelineRecorder), prefix),
      postfix: postfix == null ? null : new HarmonyMethod(typeof(TimelineRecorder), postfix)
    );
  }

  private static void Uninstall()
  {
    try
    {
      _harmony?.UnpatchAll(HarmonyId);
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("TimelineRecorder.Uninstall", exception);
    }
  }
}
