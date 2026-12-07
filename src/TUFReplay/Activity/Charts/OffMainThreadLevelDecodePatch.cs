using ADOFAI;
using HarmonyLib;
using TUFReplay.Shared.Unity;

namespace TUFReplay.Activity.Charts;

// Chart reads for the website decode level files on the thread pool. LevelEvent.Decode reads
// enableProEvents, which for non-dev players asks ADOBase.isOfficialLevel and so scrController.instance.
// While no live scrController exists (game start, scene changes) that getter calls
// FindAnyObjectByType, and a Unity call off the main thread crashes the game. Off the main thread,
// answer false: a custom level decodes that way when it is recorded in the editor or the custom
// level select, so hashes still match.
[HarmonyPatch(typeof(LevelEvent), nameof(LevelEvent.enableProEvents), MethodType.Getter)]
internal static class OffMainThreadLevelDecodePatch
{
  [HarmonyPrefix]
  private static bool Prefix(ref bool __result)
  {
    if (UnityMainThread.IsMainThread)
      return true;

    __result = false;
    return false;
  }
}
