using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TUFReplay.Replay.Seeking.Timeline;

// While ADOFAI is paused, scrFloor.LateUpdate still passes a floor's opacity to its body, outline
// and glow, but not to its icon: SetIconColor runs only while unpaused. A twirl or speed icon would
// keep the opacity it had when the drag began, floating where its floor has faded out. The preview
// passes the opacity to the icons itself, as unpaused LateUpdate does for every floor: each frame
// for the floors on screen (their scrFloor is enabled only while visible), and on a change for the
// rest. Floors are not filtered by floorIcon, which does not always match the icon drawn.
internal static class FloorIconRefresh
{
  private static List<scrFloor> _floors;
  private static float[] _shown;

  // The first refresh after this sets every icon: while paused, ADOFAI may have changed opacities
  // the icons never followed.
  internal static void Begin(List<scrFloor> floors)
  {
    _floors = floors;
    if (floors == null)
      return;
    if (_shown == null || _shown.Length != floors.Count)
      _shown = new float[floors.Count];
    for (int i = 0; i < _shown.Length; i++)
      _shown[i] = float.NaN;
  }

  internal static void Refresh()
  {
    List<scrFloor> floors = _floors;
    float[] shown = _shown;
    if (floors == null || shown == null || shown.Length != floors.Count)
      return;
    for (int i = 0; i < floors.Count; i++)
    {
      scrFloor floor = floors[i];
      if (floor is null)
        continue;
      float opacity = floor.opacity;
      if (opacity == shown[i] && !floor.enabled)
        continue;
      shown[i] = opacity;
      if (floor != null)
        floor.SetIconColor(new Color(1f, 1f, 1f, opacity));
    }
  }

  internal static void End() => _floors = null;

  // Sets every floor's icon to its opacity now, paused or not. ADOFAI's restart can redraw icons
  // white (UpdateIconSprite) and, paused, notes opacities as shown without passing them on.
  internal static void PushAllIcons(List<scrFloor> floors)
  {
    if (floors == null)
      return;
    for (int i = 0; i < floors.Count; i++)
    {
      scrFloor floor = floors[i];
      if (floor is null || floor == null)
        continue;
      floor.SetIconColor(new Color(1f, 1f, 1f, floor.opacity));
    }
  }

  private static readonly AccessTools.FieldRef<scrFloor, float> OpacityLastFrame = Resolve("opacityLastFrame");
  private static readonly AccessTools.FieldRef<scrFloor, float> GlowLastFrame = Resolve("glowMultiplierLastFrame");

  // Makes scrFloor.LateUpdate pass every floor's opacity and glow to its body, icon, outline and
  // glow again on its next unpaused frame, as it does after ADOFAI rebuilds a floor's icon.
  internal static void RedrawAllFloors(List<scrFloor> floors)
  {
    if (floors == null || OpacityLastFrame == null)
      return;
    for (int i = 0; i < floors.Count; i++)
    {
      scrFloor floor = floors[i];
      if (floor is null)
        continue;
      OpacityLastFrame(floor) = float.MinValue;
      if (GlowLastFrame != null)
        GlowLastFrame(floor) = float.MinValue;
    }
  }

  private static AccessTools.FieldRef<scrFloor, float> Resolve(string field)
  {
    try
    {
      return AccessTools.FieldRefAccess<scrFloor, float>(field);
    }
    catch (System.Exception exception)
    {
      Main.Instance?.LogException("FloorIconRefresh " + field, exception);
      return null;
    }
  }
}
