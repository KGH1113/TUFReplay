using System.Collections.Generic;
using System.Linq;

namespace TUFReplay.Replay.Seeking.Timeline;

// Effects that set game state outside the scene, with no tween and no probe: which effects key
// presses fire (SetInputEvent) and the camera's frame rate (SetFrameRate). After a handoff their
// state must be what it is at the position, whichever way the drag went, so it is rebuilt from the
// level start: reset as scnGame.ResetScene does, then every such effect that started by then runs
// again in start order.
internal static class ReplayStateEffects
{
  internal static void Reapply(List<scrFloor> floors, double songPosition)
  {
    scrController controller = ADOBase.controller;
    if (controller == null || floors == null)
      return;
    controller.ResetInputEventFfx();
    scrCamera.instance?.SetCustomFrameRate(enable: false);

    var started = new List<ffxPlusBase>();
    for (int f = 0; f < floors.Count; f++)
    {
      List<ffxPlusBase> effects = floors[f] != null ? floors[f].plusEffects : null;
      if (effects == null)
        continue;
      for (int e = 0; e < effects.Count; e++)
      {
        ffxPlusBase effect = effects[e];
        if (
          (effect is ffxSetInputEventPlus || effect is ffxSetFrameRatePlus)
          && !effect.runManually
          && effect.startTime - effect.startEffectOffset <= songPosition
        )
          started.Add(effect);
      }
    }
    if (started.Count == 0)
      return;

    VisualQuality quality =
      !ADOBase.isOfficialLevel && !Persistence.forceVisualSettings ? VisualQuality.High : controller.visualQuality;
    VisualEffects visualEffects =
      ADOBase.customLevel != null && !Persistence.forceVisualSettings ? VisualEffects.Full : controller.visualEffects;
    foreach (
      ffxPlusBase effect in started.OrderBy(fx => fx.startTime - fx.startEffectOffset).ThenBy(fx => fx.floor.seqID)
    )
    {
      if (effect.IsAllowedByVisualSettings(quality, visualEffects))
        effect.StartEffect();
    }
  }
}
