using System;
using System.Collections.Generic;
using DG.Tweening;

namespace TUFReplay.Replay.Seeking.Timeline;

// Lets ADOFAI play on from the position a released drag shows, without the checkpoint restart and
// its frozen frames. The scene already shows that position (the timeline wrote it), so what is
// left is ADOFAI's own bookkeeping:
// - the tweens: ADOFAI's own (still at the drag's start) are killed, and the recorded tweens
//   running at the position start again as live tweens, put where ADOFAI keeps them so later
//   effects end them as they would have ended the originals (ResumedTweenDeadlines ends any that
//   an effect does not find);
// - the effect queue: only the effects still to come, armed (ReplayEffectQueue);
// - the song, its clock and beat counters, the video and the hitsounds (ReplaySongSeek);
// - the planets, as if the floor was landed on in time.
// The caller has paused the game, keeps it in PlayerControl, and restarts from a checkpoint
// whenever this returns false; a failure part way through is reset by that restart.
internal static class ReplayTimelineHandoff
{
  private static readonly List<Tween> LiveTweens = new List<Tween>(256);
  private static readonly List<TweenRecord> Running = new List<TweenRecord>(256);
  private static List<scrFloor> _checkedFloors;
  private static bool _rotatesCamera;

  private struct Plan
  {
    internal scrController Controller;
    internal scrConductor Conductor;
    internal scrVfxPlus Vfx;
    internal List<scrFloor> Floors;
    internal scrPlayer[] Players;
    internal ReplayTimeline Timeline;
    internal ReplaySongSeek.Plan Song;
    internal double SongPosition;
  }

  internal static bool TryHandOff(double songPosition, out int floor, out string reason)
  {
    floor = -1;
    if (!TryPlan(songPosition, out Plan plan, out reason))
      return false;
    try
    {
      return Apply(plan, out floor, out reason);
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("ReplayTimelineHandoff", exception);
      reason = "exception";
      return false;
    }
  }

  private static bool TryPlan(double songPosition, out Plan plan, out string reason)
  {
    plan = default;
    reason = null;
    ReplayTimeline timeline = ReplayTimelineStore.Current;
    if (timeline == null)
      return Fail("no_timeline", out reason);
    if (
      !DOTweenInternals.Resolve()
      || !ReplayEffectQueue.Available
      || !ReplaySongSeek.Available
      || ReplayInPlaceSeek.PausedField == null
    )
      return Fail("game_version", out reason);

    scrController controller = ADOBase.controller;
    scrConductor conductor = ADOBase.conductor;
    scrVfxPlus vfx = scrVfxPlus.instance;
    List<scrFloor> floors = ADOBase.lm != null ? ADOBase.lm.listFloors : null;
    scrPlayerManager playerManager = ADOBase.playerManager;
    if (controller == null || conductor == null || vfx == null || floors == null || floors.Count < 2)
      return Fail("game_not_ready", out reason);
    if (playerManager?.players == null || playerManager.players.Length != 1)
      return Fail("multiplayer", out reason);
    if (!controller.paused)
      return Fail("not_paused", out reason);
    if (RotatesCamera(floors))
      return Fail("camera_rotation", out reason);

    int floor = ReplayScrubPreview.LastFloorAtOrBefore(floors, songPosition);
    scrFloor target = floors[floor];
    if (floor >= floors.Count - 1 || target == null || target.nextfloor == null)
      return Fail("level_end", out reason);
    if (target.freeroam)
      return Fail("freeroam", out reason);
    if (target.isportal)
      return Fail("portal", out reason);
    // The planet would sit inside a hold, which needs the key held from its start.
    if (target.holdLength > -1)
      return Fail("hold", out reason);

    if (!ReplaySongSeek.TryPlan(conductor, songPosition, out ReplaySongSeek.Plan song, out reason))
      return false;

    plan = new Plan
    {
      Controller = controller,
      Conductor = conductor,
      Vfx = vfx,
      Floors = floors,
      Players = playerManager.players,
      Timeline = timeline,
      Song = song,
      SongPosition = songPosition,
    };
    return true;
  }

  private static bool Apply(Plan plan, out int floor, out string reason)
  {
    reason = null;
    // Shows the exact position first; nothing is touched yet when the planets cannot be placed.
    if (!ReplayScrubPreview.ShowForHandoff(plan.Timeline, plan.SongPosition, out floor))
      return Fail("planets", out reason);

    // Callbacks such as delayed effect starts skip themselves while the game is paused. Nothing
    // else runs until this returns, so the flag is only lowered for the calls made here.
    ref bool paused = ref ReplayInPlaceSeek.PausedField(plan.Controller);
    paused = false;
    try
    {
      KillLevelTweens();
      ResumeRunningTweens(plan.Timeline, plan.SongPosition, plan.Conductor.song.pitch);
      ReplayEffectQueue.RebuildFrom(plan.Vfx, plan.Floors, plan.SongPosition, floor);
      ReplayStateEffects.Reapply(plan.Floors, plan.SongPosition);
      ReplaySongSeek.MoveSong(plan.Conductor, plan.Song);
      LandPlayers(plan, floor);
      ReplaySongSeek.SeekVideo(plan.Vfx, plan.Conductor, plan.SongPosition);
      // Hitsounds are scheduled from the checkpoint floor on (scrConductor.PlayHitTimes).
      GCS.checkpointNum = floor;
      plan.Conductor.PlayHitTimes();
      // The drag ran paused: ADOFAI noted opacities as shown without passing them to the icons.
      FloorIconRefresh.RedrawAllFloors(plan.Floors);
      FloorIconRefresh.PushAllIcons(plan.Floors);
    }
    finally
    {
      paused = true;
    }
    return true;
  }

  // Past the clear ADOFAI stays on its clear screen while the song, the effects and the tweens play
  // on (its clear texts do not tween, and its flash runs on its own timer). Puts all of that at a
  // song position there, back or forward: the scene as the timeline has it, the tweens running
  // there live again, the effects still to come queued, and the song and video there. The planets
  // orbit the last floor by the song position. The game may be paused or not.
  internal static bool TryShowClearScreen(double songPosition, bool resync, out string reason)
  {
    reason = null;
    ReplayTimeline timeline = ReplayTimelineStore.Current;
    if (timeline == null)
      return Fail("no_timeline", out reason);
    if (
      !DOTweenInternals.Resolve()
      || !ReplayEffectQueue.Available
      || !ReplaySongSeek.Available
      || ReplayInPlaceSeek.PausedField == null
    )
      return Fail("game_version", out reason);

    scrController controller = ADOBase.controller;
    scrConductor conductor = ADOBase.conductor;
    scrVfxPlus vfx = scrVfxPlus.instance;
    List<scrFloor> floors = ADOBase.lm != null ? ADOBase.lm.listFloors : null;
    scrPlayerManager playerManager = ADOBase.playerManager;
    if (
      controller == null
      || conductor == null
      || conductor.song == null
      || vfx == null
      || floors == null
      || floors.Count < 2
    )
      return Fail("game_not_ready", out reason);
    if (playerManager?.players == null || playerManager.players.Length != 1)
      return Fail("multiplayer", out reason);
    if (RotatesCamera(floors))
      return Fail("camera_rotation", out reason);

    try
    {
      ReplayScrubPreview.ShowClearScreen(timeline, songPosition, resync);
      // As in TryHandOff: delayed effect starts skip themselves while the game reads as paused.
      ref bool paused = ref ReplayInPlaceSeek.PausedField(controller);
      bool wasPaused = paused;
      paused = false;
      try
      {
        KillLevelTweens();
        ResumeRunningTweens(timeline, songPosition, conductor.song.pitch);
        ReplayEffectQueue.RebuildFrom(vfx, floors, songPosition, floors.Count - 1);
        ReplayStateEffects.Reapply(floors, songPosition);
        ReplaySongSeek.PlayOnAt(conductor, songPosition);
        ReplaySongSeek.SeekVideo(vfx, conductor, songPosition);
        FloorIconRefresh.RedrawAllFloors(floors);
        FloorIconRefresh.PushAllIcons(floors);
      }
      finally
      {
        paused = wasPaused;
      }
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("ReplayTimelineHandoff.TryShowClearScreen", exception);
      return Fail("exception", out reason);
    }
    return true;
  }

  // What scnGame.ResetScene does to the level's tweens: every playing tween that follows the game's
  // time is killed without completing (menus and overlays run on unscaled time and stay).
  private static void KillLevelTweens()
  {
    // Each call clears the list before filling it. The paused ones include those the drag paused.
    KillGameTimeTweens(DOTween.PlayingTweens(LiveTweens));
    KillGameTimeTweens(DOTween.PausedTweens(LiveTweens));
    LiveTweens.Clear();
    LiveTweenFreeze.Forget();
  }

  private static void KillGameTimeTweens(List<Tween> tweens)
  {
    if (tweens == null)
      return;
    for (int i = 0; i < tweens.Count; i++)
    {
      Tween tween = tweens[i];
      if (tween != null && tween.active && !DOTweenInternals.IsIndependentUpdate(tween))
        tween.Kill();
    }
  }

  // Oldest first, as DOTween would update the originals. A copy whose original an effect ended
  // early in the bake is also ended then (ResumedTweenDeadlines), in case the effect does not find
  // it: Flash, for one, finds its tweens by their target instead of a slot.
  private static void ResumeRunningTweens(ReplayTimeline timeline, double songPosition, double pitch)
  {
    ResumedTweenDeadlines.Reset();
    Running.Clear();
    timeline.CollectRunningTweens(Running);
    for (int i = 0; i < Running.Count; i++)
    {
      TweenRecord record = Running[i];
      Tween live = record.ResumeAt(songPosition, pitch);
      if (live == null)
        continue;
      record.Slot?.Put(live);
      ResumedTweenDeadlines.Watch(live, record, pitch);
    }
    Running.Clear();
    ResumedTweenDeadlines.Arm();
  }

  // As if the floor was hit right on time: the planet angle then follows the song position. The
  // timeline already placed the planets and set the floor's speed, direction and ease.
  private static void LandPlayers(Plan plan, int floor)
  {
    scrFloor target = plan.Floors[floor];
    for (int i = 0; i < plan.Players.Length; i++)
    {
      scrPlayer player = plan.Players[i];
      player.lastHit = target.entryTime;
      player.tapsOnThisFloor = 0;
      player.ClearMisses();
    }
    plan.Controller.rotationEaseParts = target.planetEaseParts;
    plan.Controller.rotationEasePartBehavior = target.planetEasePartBehavior;
    plan.Controller.conditionalFloor = LastConditionalFloor(plan.Floors, floor);
  }

  // The floor whose judgment events count, as ScrubToFloorNumber finds it.
  private static scrFloor LastConditionalFloor(List<scrFloor> floors, int floor)
  {
    for (int i = floor; i > 0; i--)
    {
      if (floors[i] != null && floors[i].hasConditionalChange)
        return floors[i];
    }
    return null;
  }

  // Old levels turn the camera on landing on some floors (scrFloor.rotatecamera); the timeline does
  // not follow that, so those levels restart instead.
  private static bool RotatesCamera(List<scrFloor> floors)
  {
    if (ReferenceEquals(_checkedFloors, floors))
      return _rotatesCamera;
    _checkedFloors = floors;
    _rotatesCamera = false;
    for (int i = 0; i < floors.Count && !_rotatesCamera; i++)
      _rotatesCamera = floors[i] != null && floors[i].rotatecamera != 0f;
    return _rotatesCamera;
  }

  private static bool Fail(string why, out string reason)
  {
    reason = why;
    return false;
  }
}
