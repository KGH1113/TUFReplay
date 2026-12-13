using System;
using System.Collections.Generic;
using HarmonyLib;
using TUFReplay.Replay.Timeline;
using UnityEngine;
using UnityEngine.Video;

namespace TUFReplay.Replay.Seeking;

// Moves a paused game forward to a later song position without restarting the level. It is built
// from the pieces of ADOFAI's own checkpoint scrub, but keeps everything that already happened:
// running tweens move on by the skipped time, and only the floor hits and effects between the
// current position and the target run. The caller must be in PlayerControl and paused. Anything
// this cannot reproduce returns a reason before the game is touched, and the caller restarts from
// a checkpoint instead.
internal static class ReplayInPlaceSeek
{
  internal static readonly AccessTools.FieldRef<scrController, bool> PausedField = ReplaySongSeek.TryFieldRef<
    scrController,
    bool
  >("_paused");
  private static readonly AccessTools.FieldRef<scrVfxPlus, int> CurrentVfxIndex = ReplaySongSeek.TryFieldRef<
    scrVfxPlus,
    int
  >("currentVfxIndex");

  private struct Plan
  {
    public scrController Controller;
    public scrConductor Conductor;
    public scrVfxPlus Vfx;
    public List<scrFloor> Floors;
    public scrPlayer[] Players;
    public AudioSource Song;
    public int FromFloor;
    public int ToFloor;
    public double CurrentSongPosition;
    public double TargetSongPosition;
    public ReplaySongSeek.Plan SongSeek;
  }

  internal static bool TrySeekForward(double targetSongPosition, out int targetFloor, out string reason)
  {
    targetFloor = -1;
    if (!TryPlan(targetSongPosition, out Plan plan, out reason))
      return false;

    targetFloor = plan.ToFloor;
    try
    {
      Apply(plan);
      return true;
    }
    catch (Exception exception)
    {
      // The game is partly moved; the checkpoint restart the caller falls back to resets all of it.
      Main.Instance?.LogException("ReplayInPlaceSeek", exception);
      reason = "exception";
      return false;
    }
  }

  private static bool TryPlan(double targetSongPosition, out Plan plan, out string reason)
  {
    plan = default;
    reason = null;
    if (PausedField == null || CurrentVfxIndex == null || !ReplaySongSeek.Available)
      return Fail("game_version", out reason);

    scrController controller = ADOBase.controller;
    scrConductor conductor = ADOBase.conductor;
    scrVfxPlus vfx = scrVfxPlus.instance;
    List<scrFloor> floors = ADOBase.lm != null ? ADOBase.lm.listFloors : null;
    scrPlayerManager playerManager = ADOBase.playerManager;
    if (
      controller == null
      || conductor == null
      || vfx == null
      || vfx.effects == null
      || floors == null
      || floors.Count < 2
      || playerManager == null
      || playerManager.players == null
    )
      return Fail("game_not_ready", out reason);
    if (playerManager.players.Length != 1)
      return Fail("multiplayer", out reason);
    if (!controller.paused)
      return Fail("not_paused", out reason);

    AudioSource song = conductor.song;
    if (!conductor.hasSongStarted || song == null || !(song.pitch > 0f))
      return Fail("song_not_started", out reason);

    double currentSongPosition = conductor.songposition_minusi;
    if (!(targetSongPosition > currentSongPosition))
      return Fail("not_forward", out reason);

    scrPlanet planet = playerManager.players[0].planetarySystem?.chosenPlanet;
    scrFloor currentFloor = planet != null ? planet.currfloor : null;
    if (currentFloor == null)
      return Fail("no_current_floor", out reason);

    int fromFloor = currentFloor.seqID;
    int toFloor = LastFloorAtOrBefore(floors, targetSongPosition, fromFloor);
    if (toFloor >= floors.Count - 1 || floors[toFloor].nextfloor == null)
      return Fail("level_end", out reason);
    for (int i = fromFloor; i <= toFloor; i++)
    {
      scrFloor floor = floors[i];
      if (floor == null)
        return Fail("floor_missing", out reason);
      if (floor.freeroam)
        return Fail("freeroam", out reason);
      if (floor.isportal)
        return Fail("portal", out reason);
    }
    // The planet would leave or land inside a hold, which needs the key held from its start.
    if (floors[fromFloor].holdLength > -1)
      return Fail("hold_current", out reason);
    if (floors[toFloor].holdLength > -1)
      return Fail("hold_target", out reason);

    if (!ReplaySongSeek.TryPlan(conductor, targetSongPosition, out ReplaySongSeek.Plan songPlan, out reason))
      return false;

    plan = new Plan
    {
      Controller = controller,
      Conductor = conductor,
      Vfx = vfx,
      Floors = floors,
      Players = playerManager.players,
      Song = song,
      FromFloor = fromFloor,
      ToFloor = toFloor,
      CurrentSongPosition = currentSongPosition,
      TargetSongPosition = targetSongPosition,
      SongSeek = songPlan,
    };
    return true;
  }

  private static void Apply(Plan plan)
  {
    // Callbacks such as delayed effect starts skip themselves while the game is paused. Nothing
    // else runs until this returns, so the flag is only lowered for the calls made here.
    ref bool paused = ref PausedField(plan.Controller);
    paused = false;
    try
    {
      float skippedSeconds = (float)((plan.TargetSongPosition - plan.CurrentSongPosition) / plan.Song.pitch);
      ReplayTweenAdvancer.Advance(skippedSeconds);

      ReplaySongSeek.MoveSong(plan.Conductor, plan.SongSeek);

      MovePlayers(plan);

      RunFloorHits(plan);

      ScrubEffects(plan);

      SnapCamera(plan);
      ReplaySongSeek.SeekVideo(plan.Vfx, plan.Conductor, plan.TargetSongPosition);

      // Schedules the hitsounds from the new position, after the effects that may play sounds.
      plan.Conductor.PlayHitTimes();
    }
    finally
    {
      paused = true;
    }
  }

  // As if the target floor was hit right on time: the planet angle then follows the song position.
  private static void MovePlayers(Plan plan)
  {
    scrFloor floor = plan.Floors[plan.ToFloor];
    for (int i = 0; i < plan.Players.Length; i++)
    {
      scrPlayer player = plan.Players[i];
      player.lastHit = floor.entryTime;
      player.tapsOnThisFloor = 0;
      player.ClearMisses();
      player.planetarySystem.ScrubToFloorNumber(plan.ToFloor, null, movePos: true, doingRevive: false);
    }
    plan.Controller.rotationEaseParts = floor.planetEaseParts;
    plan.Controller.rotationEasePartBehavior = floor.planetEasePartBehavior;
  }

  // What landing on each skipped floor does besides lighting it, which the caller handles.
  private static void RunFloorHits(Plan plan)
  {
    scrCamera camera = plan.Controller.camy;
    scrPlanet planet = plan.Players[0].planetarySystem.chosenPlanet;
    bool rotated = false;
    for (int i = plan.FromFloor + 1; i <= plan.ToFloor; i++)
    {
      scrFloor floor = plan.Floors[i];
      if (camera != null && !floor.hasLit && floor.rotatecamera != 0f)
      {
        camera.torot += floor.rotatecamera;
        rotated = true;
      }

      List<ffxPlusBase> effects = floor.plusEffects;
      if (effects == null)
        continue;
      for (int j = 0; j < effects.Count; j++)
      {
        ffxPlusBase effect = effects[j];
        if (effect != null && effect.runOnHit && !effect.triggered && !(effect is ffxCheckpoint))
          planet.DoFFX(effect);
      }
    }
    if (rotated)
      camera.fromrot = camera.torot;
  }

  private static void ScrubEffects(Plan plan)
  {
    scrVfxPlus vfx = plan.Vfx;
    int pausedTweensBefore = vfx.pausedTweens.Count;
    ReplayEffectScrubber.ScrubTo(vfx, (float)plan.SongSeek.MusicTime);
    // ADOFAI resumes these in PlayerControl_Enter, which a seek inside PlayerControl never reaches;
    // they already play.
    int added = vfx.pausedTweens.Count - pausedTweensBefore;
    if (added > 0)
      vfx.pausedTweens.RemoveRange(pausedTweensBefore, added);
    // The list now holds only effects that have not started, in start order.
    CurrentVfxIndex(vfx) = 0;
  }

  // In follow mode the camera eases toward the planet after each hit; jump to it instead of
  // flying over the skipped part of the track.
  private static void SnapCamera(Plan plan)
  {
    scrCamera camera = plan.Controller.camy;
    scrPlanet planet = plan.Players[0].planetarySystem.chosenPlanet;
    if (camera == null || !camera.followMode || planet == null)
      return;

    Vector2 planetPosition = planet.transform.position;
    camera.topos = planetPosition;
    camera.frompos = planetPosition + camera.offset + camera.holdOffset;
    camera.pos = camera.frompos;
    camera.transform.localPosition = camera.pos + camera.shake;
  }

  private static int LastFloorAtOrBefore(List<scrFloor> floors, double songPosition, int fromFloor)
  {
    int low = fromFloor;
    int high = floors.Count - 1;
    while (low < high)
    {
      int middle = low + (high - low + 1) / 2;
      if (floors[middle].entryTime <= songPosition)
        low = middle;
      else
        high = middle - 1;
    }
    return low;
  }

  private static bool Fail(string why, out string reason)
  {
    reason = why;
    return false;
  }
}
