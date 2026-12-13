using HarmonyLib;
using TUFReplay.Replay.Seeking.Timeline;
using UnityEngine;

namespace TUFReplay.Replay.Patches;

[HarmonyPatch]
internal static class ReplayScrubPreviewPatches
{
  // The preview moves decorations through the planets; their hitboxes must not kill the planet or
  // fire their events while it does.
  [HarmonyPatch(typeof(scrDecoration), nameof(scrDecoration.HitboxTriggerAction))]
  [HarmonyPrefix]
  private static bool OnHitboxTriggerActionPrefix() => !ReplayScrubPreview.Active;

  // ADOFAI leaves the planet out of a planet-following decoration's position while the game is
  // paused, and the preview runs paused; add it back as unpaused play does.
  [HarmonyPatch(typeof(scrDecoration), nameof(scrDecoration.UpdatePosition))]
  [HarmonyPostfix]
  private static void OnUpdatePositionPostfix(scrDecoration __instance)
  {
    if (
      !ReplayScrubPreview.Active
      || __instance.followPlanet == null
      || ADOBase.controller == null
      || !ADOBase.controller.paused
    )
      return;
    Vector2 position =
      (Vector2)__instance.pivotTrans.localPosition + (Vector2)__instance.followPlanet.transform.position;
    __instance.pivotTrans.localPosition = position;
    __instance.parallax.SetNewStartPosition(position);
    __instance.parallax.posCamAtStart = position;
    if (ADOBase.customLevel != null || __instance.parallax.enabled)
      __instance.parallax.SetTrans();
  }

  // The resets around a replay's start come right after ADOFAI loaded the level's assets. Loading
  // them again would start a second custom-sound load next to the first, which then fails adding
  // the same sound twice.
  [HarmonyPatch(typeof(scnGame), nameof(scnGame.ReloadAssets))]
  [HarmonyPrefix]
  private static bool OnReloadAssetsPrefix() => !ReplayStartHold.SkipAssetReload;
}
