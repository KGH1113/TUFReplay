using System;
using DG.Tweening;
using HarmonyLib;

namespace TUFReplay.Replay.Seeking.Timeline;

// scrFloor.TweenOpacity with no duration sets the floor's opacity field at once and makes no tween,
// so the tween recorder never sees it. MoveTrack does this for instant fades (a chart can hide and
// show whole ranges of floors this way), and AnimateTrack for the floors it hides before they
// appear. While a bake records, each such write becomes an instant record of its own, numbered and
// stamped when it happens, so it lands after the tween it replaced.
internal static class FloorOpacityWrites
{
  internal static void Install(Harmony harmony)
  {
    System.Reflection.MethodInfo target = AccessTools.Method(typeof(scrFloor), nameof(scrFloor.TweenOpacity));
    if (target == null)
      throw new MissingMethodException("scrFloor.TweenOpacity was not found.");
    harmony.Patch(
      target,
      prefix: new HarmonyMethod(typeof(FloorOpacityWrites), nameof(Before)),
      postfix: new HarmonyMethod(typeof(FloorOpacityWrites), nameof(After))
    );
  }

  private static void Before(scrFloor __instance, out float __state) => __state = __instance.opacity;

  private static void After(scrFloor __instance, float duration, Tween __result, float __state)
  {
    if (__result != null || duration > 0f || !TimelineRecorder.Capturing)
      return;
    float before = __state;
    float after = __instance.opacity;
    if (before.Equals(after))
      return;
    scrFloor floor = __instance;
    var record = new InstantRecord(
      () => Apply(floor, before),
      () => Apply(floor, after),
      (Action<scrFloor, float>)Apply,
      new object[] { floor }
    );
    record.Seq = TimelineRecorder.NextSeq();
    record.Start = TimelineRecorder.Clock;
    record.End = record.Start;
    TimelineRecorder.Add(record);
  }

  private static void Apply(scrFloor floor, float opacity)
  {
    if (floor != null)
      floor.opacity = opacity;
  }
}
