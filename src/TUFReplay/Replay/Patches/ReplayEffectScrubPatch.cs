using HarmonyLib;
using TUFReplay.Replay.Seeking;
using TUFReplay.Replay.Sessions;

namespace TUFReplay.Replay.Patches;

// A timeline seek that restarts from a checkpoint starts every effect up to the target at once.
// Use the single-pass scrub for it; ADOFAI's shifts the whole effect list once per started effect.
[HarmonyPatch(typeof(scrVfxPlus), nameof(scrVfxPlus.ScrubToTime))]
internal static class ReplayEffectScrubPatch
{
  [HarmonyPrefix]
  private static bool Prefix(scrVfxPlus __instance, float t)
  {
    if (
      ReplayFeature.Instance == null
      || !ReplayFeature.Instance.Active
      || !ReplaySessionService.IsTimelineRestartPending
    )
      return true;

    ReplayEffectScrubber.ScrubTo(__instance, t);
    return false;
  }
}
