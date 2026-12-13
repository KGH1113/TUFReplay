using System;
using DG.Tweening;
using HarmonyLib;

namespace TUFReplay.Replay.Seeking.Timeline;

// DOTween keeps the fields a recorded tween needs internal. These accessors read and write them
// without publicizing the assembly. Resolve() reports false when a DOTween update renamed one, so
// the timeline turns itself off instead of failing mid-bake.
internal static class DOTweenInternals
{
  internal static Type TweenManagerType { get; private set; }
  internal static AccessTools.FieldRef<Tween, float> Duration { get; private set; }
  internal static AccessTools.FieldRef<Tween, int> Loops { get; private set; }
  internal static AccessTools.FieldRef<Tween, LoopType> LoopTypeRef { get; private set; }
  internal static AccessTools.FieldRef<Tween, Ease> EaseType { get; private set; }
  internal static AccessTools.FieldRef<Tween, EaseFunction> CustomEase { get; private set; }
  internal static AccessTools.FieldRef<Tween, bool> StartupDone { get; private set; }
  internal static AccessTools.FieldRef<Tween, bool> IsComplete { get; private set; }
  internal static AccessTools.FieldRef<Tween, int> CompletedLoops { get; private set; }
  internal static AccessTools.FieldRef<Tween, float> Delay { get; private set; }
  internal static AccessTools.FieldRef<Tween, float> FullDuration { get; private set; }
  internal static AccessTools.FieldRef<Tween, UpdateType> UpdateTypeRef { get; private set; }
  internal static AccessTools.FieldRef<Tween, bool> IsIndependentUpdate { get; private set; }
  internal static Action<Tween, bool> SetActive { get; private set; }

  private static Action<UpdateType, float, float> _update;
  private static bool _resolved;
  private static bool _available;

  internal static bool Resolve()
  {
    if (_resolved)
      return _available;
    _resolved = true;
    try
    {
      TweenManagerType = AccessTools.TypeByName("DG.Tweening.Core.TweenManager");
      Duration = AccessTools.FieldRefAccess<Tween, float>("duration");
      Loops = AccessTools.FieldRefAccess<Tween, int>("loops");
      LoopTypeRef = AccessTools.FieldRefAccess<Tween, LoopType>("loopType");
      EaseType = AccessTools.FieldRefAccess<Tween, Ease>("easeType");
      CustomEase = AccessTools.FieldRefAccess<Tween, EaseFunction>("customEase");
      StartupDone = AccessTools.FieldRefAccess<Tween, bool>("startupDone");
      IsComplete = AccessTools.FieldRefAccess<Tween, bool>("isComplete");
      CompletedLoops = AccessTools.FieldRefAccess<Tween, int>("completedLoops");
      Delay = AccessTools.FieldRefAccess<Tween, float>("delay");
      FullDuration = AccessTools.FieldRefAccess<Tween, float>("fullDuration");
      UpdateTypeRef = AccessTools.FieldRefAccess<Tween, UpdateType>("updateType");
      IsIndependentUpdate = AccessTools.FieldRefAccess<Tween, bool>("isIndependentUpdate");
      SetActive =
        (Action<Tween, bool>)
          Delegate.CreateDelegate(typeof(Action<Tween, bool>), AccessTools.PropertySetter(typeof(Tween), "active"));
      _update = AccessTools.MethodDelegate<Action<UpdateType, float, float>>(
        AccessTools.Method(TweenManagerType, "Update", new[] { typeof(UpdateType), typeof(float), typeof(float) })
      );
      _available = true;
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("DOTweenInternals", exception);
      _available = false;
    }
    return _available;
  }

  // What DOTweenComponent.Update does each frame, with a chosen delta. Tween values are closed-form
  // in their position, so one large step lands on the same values as many small ones. Tweens on
  // unscaled time (menus, overlays) get no time, since they do not follow the song.
  internal static void Advance(float seconds)
  {
    if (seconds > 0f)
      _update(UpdateType.Normal, seconds, 0f);
  }
}
