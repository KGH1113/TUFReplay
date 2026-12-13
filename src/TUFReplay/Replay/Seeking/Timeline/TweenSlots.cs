using System;
using System.Collections.Generic;
using DG.Tweening;

namespace TUFReplay.Replay.Seeking.Timeline;

// Notes, while baking, where ADOFAI kept each tween an effect just made, for the effects whose
// tweens a later effect looks up to end (TweenSlot). Tweens kept only in the effect's own fields
// are ended by nothing else and need no slot.
internal static class TweenSlots
{
  private static readonly Dictionary<Tween, TweenRecord> Pending = new Dictionary<Tween, TweenRecord>();

  internal static void Assign(ffxPlusBase effect, List<KeyValuePair<Tween, TweenRecord>> created)
  {
    if (created == null || created.Count == 0 || effect == null)
      return;
    Pending.Clear();
    for (int i = 0; i < created.Count; i++)
      Pending[created[i].Key] = created[i].Value;
    try
    {
      switch (effect)
      {
        case ffxMoveFloorPlus move:
          FromFloors(move.start, move.end, move.gapLength);
          break;
        case ffxRecolorFloorPlus recolor:
          FromFloors(recolor.start, recolor.end, recolor.gapLength);
          break;
        case ffxFloorAppearPlus appear:
          FromFloor(appear.floor);
          break;
        case ffxFloorDisappearPlus disappear:
          FromFloor(disappear.floor);
          break;
        case ffxSetFilterPlus setFilter:
          FromDictionary((setFilter.vfx != null ? setFilter.vfx : scrVfxPlus.instance)?.filterTween);
          break;
        case ffxSetFilterAdvancedPlus advanced:
          FromAdvancedFilter(advanced.filterName);
          break;
        case ffxMoveDecorationsPlus move:
          if (move.decManager != null && move.targetTags != null)
            foreach (scrDecoration decoration in move.decManager.GetTaggedDecorations(move.targetTags))
              FromDictionary(decoration != null ? decoration.eventTweens : null);
          break;
        case ffxSetObjectPlus setObject:
          if (setObject.decManager != null && setObject.targetTags != null)
            foreach (
              scrObjectDecoration decoration in setObject.decManager.GetTaggedDecorations<scrObjectDecoration>(
                setObject.targetTags
              )
            )
            {
              if (decoration == null)
                continue;
              FromDictionary(decoration.objectTweens);
              FromFloor(decoration.floor);
            }
          break;
        case ffxScalePlanetsPlus _:
          FromPlanetScales();
          break;
        case ffxCameraPlus _:
          FromStaticFields(typeof(ffxCameraPlus), CameraFields);
          break;
        case ffxShakeScreenPlus _:
          FromStaticFields(typeof(ffxShakeScreenPlus), ShakeFields);
          break;
        case ffxBloomPlus _:
          FromStaticFields(typeof(ffxBloomPlus), BloomFields);
          break;
        case ffxScreenTilePlus _:
          FromStaticFields(typeof(ffxScreenTilePlus), TileFields);
          break;
        case ffxSetDefaultText _:
          FromStaticFields(typeof(ffxSetDefaultText), DefaultTextFields);
          break;
      }
    }
    finally
    {
      Pending.Clear();
    }
  }

  // Kept in static fields shared by every event of the kind. Flash needs none: the next flash ends
  // every tween on the plane's material (DOTween.Kill(material, true)), and the copy keeps that target.
  private static readonly string[] CameraFields = { "moveXTween", "moveYTween", "rotationTween", "zoomTween" };
  private static readonly string[] ShakeFields = { "shakeTween" };
  private static readonly string[] BloomFields = { "thresholdTween", "intensityTween", "colorTween" };
  private static readonly string[] TileFields = { "tweenX", "tweenY" };
  private static readonly string[] DefaultTextFields =
  {
    "_defaultTextColorTween",
    "_defaultTextShadowColorTween",
    "_levelTitlePositionTween",
  };

  private static readonly Dictionary<(Type, string), System.Reflection.FieldInfo> StaticFields =
    new Dictionary<(Type, string), System.Reflection.FieldInfo>();
  private static System.Reflection.FieldInfo _advancedFilterTweens;

  private static void FromStaticFields(Type owner, string[] names)
  {
    for (int i = 0; i < names.Length && Pending.Count > 0; i++)
    {
      System.Reflection.FieldInfo field = StaticField(owner, names[i]);
      if (field?.GetValue(null) is Tween tween && Pending.TryGetValue(tween, out TweenRecord record))
      {
        record.Slot = new StaticFieldTweenSlot(field);
        Pending.Remove(tween);
      }
    }
  }

  private static System.Reflection.FieldInfo StaticField(Type owner, string name)
  {
    if (!StaticFields.TryGetValue((owner, name), out System.Reflection.FieldInfo field))
    {
      field = HarmonyLib.AccessTools.Field(owner, name);
      if (field != null && (!field.IsStatic || field.FieldType != typeof(Tween)))
        field = null;
      StaticFields[(owner, name)] = field;
    }
    return field;
  }

  // ffxSetFilterAdvancedPlus.filterFieldTweens[camera object][filter name][field name].
  private static void FromAdvancedFilter(string filterName)
  {
    if (filterName == null)
      return;
    _advancedFilterTweens ??= HarmonyLib.AccessTools.Field(typeof(ffxSetFilterAdvancedPlus), "filterFieldTweens");
    if (
      !(
        _advancedFilterTweens?.GetValue(null)
        is Dictionary<UnityEngine.GameObject, Dictionary<string, Dictionary<string, Tween>>> byObject
      )
    )
      return;
    foreach (Dictionary<string, Dictionary<string, Tween>> byFilter in byObject.Values)
    {
      if (byFilter != null && byFilter.TryGetValue(filterName, out Dictionary<string, Tween> byField))
        FromDictionary(byField);
      if (Pending.Count == 0)
        return;
    }
  }

  // ScalePlanets keeps its tween in each target planet's scaleTween, of every player.
  private static void FromPlanetScales()
  {
    scrPlayerManager players = ADOBase.playerManager;
    if (players?.players == null)
      return;
    foreach (scrPlayer player in players.players)
    {
      List<scrPlanet> planets = player?.planetarySystem?.allPlanets;
      if (planets == null)
        continue;
      for (int i = 0; i < planets.Count; i++)
      {
        scrPlanet planet = planets[i];
        if (
          planet != null
          && planet.scaleTween != null
          && Pending.TryGetValue(planet.scaleTween, out TweenRecord record)
        )
        {
          record.Slot = new SetterTweenSlot(tween => planet.scaleTween = tween);
          Pending.Remove(planet.scaleTween);
        }
      }
    }
  }

  private static void FromFloors(int start, int end, int gapLength)
  {
    List<scrFloor> floors = ADOBase.lm?.listFloors;
    if (floors == null)
      return;
    int first = Math.Max(0, Math.Min(start, end));
    int last = Math.Min(floors.Count - 1, Math.Max(start, end));
    int step = 1 + Math.Max(0, gapLength);
    for (int i = first; i <= last && Pending.Count > 0; i += step)
      FromFloor(floors[i]);
  }

  private static void FromFloor(scrFloor floor)
  {
    if (floor != null)
      FromDictionary(floor.moveTweens);
  }

  private static void FromDictionary<TKey>(Dictionary<TKey, Tween> owner)
  {
    if (owner == null)
      return;
    foreach (KeyValuePair<TKey, Tween> entry in owner)
    {
      if (entry.Value == null || !Pending.TryGetValue(entry.Value, out TweenRecord record))
        continue;
      record.Slot = new DictionaryTweenSlot<TKey>(owner, entry.Key);
      Pending.Remove(entry.Value);
      if (Pending.Count == 0)
        return;
    }
  }
}
