using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;

namespace TUFReplay.Replay.Seeking.Timeline;

// scrVfxPlus.Update starts the scheduled effects in scrVfxPlus.effects in order once the song
// reaches them and marks each as started. After a handoff the list must hold exactly the effects
// still to come from the song position, whichever way the drag went: the ones skipped over are
// marked as started (the timeline already shows what they did), and on a drag back the ones that
// had run are armed again. Which effects belong in the list follows scnGame.PrepVfx.
internal static class ReplayEffectQueue
{
  private static readonly AccessTools.FieldRef<scrVfxPlus, int> CurrentVfxIndex = Resolve();

  internal static bool Available => CurrentVfxIndex != null;

  // currentFloor is the floor the planet is on; floor-hit effects of later floors run again when
  // the planet lands on them.
  internal static void RebuildFrom(scrVfxPlus vfx, List<scrFloor> floors, double songPosition, int currentFloor)
  {
    var pending = new List<ffxPlusBase>();
    for (int f = 0; f < floors.Count; f++)
    {
      scrFloor floor = floors[f];
      List<ffxPlusBase> effects = floor != null ? floor.plusEffects : null;
      if (effects == null)
        continue;
      for (int e = 0; e < effects.Count; e++)
      {
        ffxPlusBase effect = effects[e];
        if (effect == null)
          continue;
        if (IsConditional(effect) || effect.runManually)
        {
          effect.triggered = true;
          continue;
        }
        if (effect.runOnHit)
        {
          effect.triggered = floor.seqID <= currentFloor;
          continue;
        }
        // PlaySound starts a second early to schedule its sound for its own time; one whose sound
        // is still to come stays queued, and starting again at once schedules it.
        double from = effect is ffxPlaySound ? effect.startTime : effect.startTime - effect.startEffectOffset;
        bool started = from <= songPosition;
        effect.triggered = started;
        if (!started)
          pending.Add(effect);
      }
    }
    // PrepVfx's order; OrderBy keeps the floor's own order for equal keys.
    vfx.effects = pending.OrderBy(fx => fx.startTime - fx.startEffectOffset).ThenBy(fx => fx.floor.seqID).ToList();
    CurrentVfxIndex(vfx) = 0;
    // ADOFAI resumes these on entering PlayerControl, which a handoff inside PlayerControl never does.
    vfx.pausedTweens?.Clear();
  }

  // Effects fired by judgments: PrepVfx marks them started and keeps them out of the list.
  private static bool IsConditional(ffxPlusBase effect)
  {
    bool[] conditions = effect.conditionalInfo;
    if (conditions == null)
      return false;
    for (int i = 0; i < conditions.Length; i++)
    {
      if (conditions[i])
        return true;
    }
    return false;
  }

  private static AccessTools.FieldRef<scrVfxPlus, int> Resolve()
  {
    try
    {
      return AccessTools.FieldRefAccess<scrVfxPlus, int>("currentVfxIndex");
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("ReplayEffectQueue currentVfxIndex", exception);
      return null;
    }
  }
}
