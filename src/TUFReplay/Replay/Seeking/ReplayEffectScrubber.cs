using System;
using System.Collections.Generic;

namespace TUFReplay.Replay.Seeking;

// Same result as scrVfxPlus.ScrubToTime: every untriggered effect that started by the given music
// time starts and jumps to its state at that time, and triggered effects leave the list. ADOFAI
// removes each triggered effect with List.Remove, which shifts the rest of the list every time;
// this keeps the untriggered ones in a single pass instead.
internal static class ReplayEffectScrubber
{
  internal static void ScrubTo(scrVfxPlus vfx, float musicTime)
  {
    List<ffxPlusBase> effects = vfx != null ? vfx.effects : null;
    if (effects == null)
      return;

    scrController controller = ADOBase.controller;
    VisualQuality visualQuality =
      !ADOBase.isOfficialLevel && !Persistence.forceVisualSettings ? VisualQuality.High : controller.visualQuality;
    VisualEffects visualEffects =
      ADOBase.customLevel != null && !Persistence.forceVisualSettings ? VisualEffects.Full : controller.visualEffects;

    int kept = 0;
    bool failureLogged = false;
    for (int i = 0; i < effects.Count; i++)
    {
      ffxPlusBase effect = effects[i];
      if (effect is null)
      {
        effects[kept++] = effect;
        continue;
      }

      if (!effect.triggered && effect.IsAllowedByVisualSettings(visualQuality, visualEffects))
      {
        try
        {
          effect.ScrubToTime(musicTime);
        }
        catch (Exception exception)
        {
          // ADOFAI's loop would stop here and leave every later effect unstarted.
          if (!failureLogged)
            Main.Instance?.LogException("ReplayEffectScrubber " + effect.GetType().Name, exception);
          failureLogged = true;
        }
      }

      if (!effect.triggered)
        effects[kept++] = effect;
    }
    effects.RemoveRange(kept, effects.Count - kept);
  }
}
