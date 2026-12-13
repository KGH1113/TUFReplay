using System.Collections.Generic;
using DG.Tweening;
using HarmonyLib;

namespace TUFReplay.Replay.Seeking;

// Moves every running level tween forward as if the given real time had passed, so effects that
// were already running when a seek starts end where they would be at the target. Callbacks fire
// as they would during play, which also starts effects delayed by an angle offset.
internal static class ReplayTweenAdvancer
{
  // Tweens on unscaled time belong to menus and overlays, not to the level.
  private static readonly AccessTools.FieldRef<Tween, bool> IsIndependentUpdate = AccessTools.FieldRefAccess<
    Tween,
    bool
  >("isIndependentUpdate");
  private static readonly AccessTools.FieldRef<Tween, float> ElapsedDelay = AccessTools.FieldRefAccess<Tween, float>(
    "elapsedDelay"
  );

  // Tweens in skip are left where they are.
  internal static int Advance(float seconds, HashSet<Tween> skip = null)
  {
    if (seconds <= 0f)
      return 0;

    List<Tween> tweens = DOTween.PlayingTweens();
    if (tweens == null)
      return 0;

    int advanced = 0;
    for (int i = 0; i < tweens.Count; i++)
    {
      Tween tween = tweens[i];
      // A callback of an earlier tween may have killed this one.
      if (tween == null || !tween.active || IsIndependentUpdate(tween) || (skip != null && skip.Contains(tween)))
        continue;

      float step = seconds * tween.timeScale * DOTween.timeScale;
      float delayLeft = tween.Delay() - tween.ElapsedDelay();
      if (delayLeft > 0f)
      {
        if (delayLeft > step)
        {
          ElapsedDelay(tween) += step;
          continue;
        }
        step -= delayLeft;
      }

      float position = tween.Elapsed(includeLoops: true) + step;
      if (tween.Loops() >= 0)
      {
        float end = tween.Duration(includeLoops: true);
        if (position > end)
          position = end;
      }
      tween.GotoWithCallbacks(position, andPlay: true);
      advanced++;
    }
    return advanced;
  }
}
