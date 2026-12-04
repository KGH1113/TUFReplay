using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TUFReplay.Replay.Playback;

namespace TUFReplay.Replay.Patches;

// A replayed hit goes through SwitchChosen without a key press time, so ADOFAI judges it from the
// planet angle (GetHitMarginInDeg). A recording made with asynchronous input was judged from the
// key press time (GetHitMarginInSec), and the two clocks can be a fraction of a millisecond apart.
// A hit near a judgment edge then changes judgment, and a recorded Late judged Too Late leaves the
// planet on its tile. While the replay applies a hit, these functions return the recorded judgment.
[HarmonyPatch]
internal static class ReplayHitMarginPatch
{
  [HarmonyPrepare]
  private static bool Prepare() => TargetMethods().Any();

  [HarmonyTargetMethods]
  private static IEnumerable<MethodBase> TargetMethods() =>
    typeof(scrMisc)
      .GetMethods(BindingFlags.Public | BindingFlags.Static)
      .Where(method =>
        method.ReturnType == typeof(HitMargin) && method.Name.StartsWith("GetHitMargin", StringComparison.Ordinal)
      );

  [HarmonyPrefix]
  private static bool Prefix(ref HitMargin __result)
  {
    if (!ReplayHitMarginOverride.TryGet(out HitMargin margin))
      return true;

    __result = margin;
    return false;
  }
}
