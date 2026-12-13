using System;
using System.Collections.Generic;
using TUFReplay.Replay.Sessions;
using UnityEngine;

namespace TUFReplay.Replay.Seeking.Timeline;

// Shows the replay at the dragged position while the timeline handle moves. The level is normally
// baked into a timeline while the replay starts; when it was not, the first drag bakes it. Every
// frame of a drag, the timeline moves the
// tracks, decorations, camera values and filters to the handle's song position, and the planets
// and camera follow are placed there directly. ADOFAI stays paused the whole time. Releasing the
// handle lets ADOFAI play on from the shown position (ReplayTimelineHandoff), or restarts it at the
// target where that is not possible.
internal static class ReplayScrubPreview
{
  private static ReplayTimeline _timeline;

  private static bool _active;
  private static bool _touched;

  // The scene is put on the timeline at the grab's position one frame after the grab, when the
  // paused game's deltaTime is zero (LiveTweenFreeze has the rest).
  private static bool _syncPending;
  private static int _grabFrame;
  private static double _origin = double.NaN;
  private static double _target = double.NaN;
  private static double _shown = double.NaN;
  private static int _planetFloor = -1;
  private static int _litFloor = -1;

  // Past a cleared run's end the timeline still moves the scene, but the planets do not change
  // floor: from the run they stay where the clear happened, and on the clear screen, where they
  // orbit the last floor by the song position, only their angle follows.
  private static double _planetLimit = double.PositiveInfinity;
  private static bool _planetsOrbitLastFloor;

  internal static bool Active => _active;

  // Starts showing the drag. Bakes the level the first time; that takes a moment.
  internal static bool Begin(double originSongPosition)
  {
    if (_active)
      return true;
    _timeline = ReplayTimelineStore.Current;
    if (_timeline == null)
    {
      // A level whose bake failed is not baked again on every drag event.
      if (ReplayTimelineStore.FailedForCurrentLevel)
        return false;
      // The bake resets the scene even when it fails, so the release must restart ADOFAI.
      _touched = true;
      TimelineBake bake = TimelineBake.Begin();
      _timeline = bake?.RunToCompletion();
      if (_timeline == null)
      {
        ReplayTimelineStore.MarkFailed();
        return false;
      }
      // The bake leaves the scene at the level start, where its cursor already is.
      ReplayTimelineStore.Set(_timeline);
      _syncPending = false;
    }
    else
    {
      LiveTweenFreeze.Pause();
      _syncPending = true;
      _grabFrame = Time.frameCount;
    }
    _origin = originSongPosition;
    _planetFloor = -1;
    _litFloor = -1;
    FloorIconRefresh.Begin(ADOBase.lm?.listFloors);

    ClearPlanetParticles();
    _active = true;
    _touched = true;
    _target = originSongPosition;
    _shown = double.NaN;
    return true;
  }

  // Puts every recorded property on the timeline at the grab's position, whatever ADOFAI's own
  // play or restart left in the scene.
  private static void SyncToGrab()
  {
    _syncPending = false;
    _timeline.ResyncTo(_origin);
  }

  // For the drag about to show: where the planets stop changing floor, and whether they are on the
  // clear screen (see _planetLimit).
  internal static void SetPlanetMode(double planetLimit, bool orbitLastFloor)
  {
    _planetLimit = planetLimit;
    _planetsOrbitLastFloor = orbitLastFloor;
  }

  internal static void SetTarget(double songPosition)
  {
    if (!_active)
      return;
    _target = songPosition;
  }

  // Ends the drag. Returns true when the preview changed the scene, which then needs a handoff or a
  // restart.
  internal static bool End()
  {
    // Released or cancelled in the grab's own frame: the handoff that follows starts from the
    // grab's position.
    if (_active && _syncPending && _timeline != null)
      SyncToGrab();
    bool touched = _touched;
    _active = false;
    _touched = false;
    _syncPending = false;
    _origin = double.NaN;
    _target = double.NaN;
    _shown = double.NaN;
    _planetLimit = double.PositiveInfinity;
    _planetsOrbitLastFloor = false;
    FloorIconRefresh.End();
    return touched;
  }

  internal static void Invalidate()
  {
    // The replay is gone; its scene is not put on the timeline any more.
    _syncPending = false;
    End();
    LiveTweenFreeze.Release();
    _timeline = null;
    ReplayTimelineStore.Clear();
    ResumedTweenDeadlines.Reset();
  }

  // Applies the latest dragged position once per frame; between drags, ends resumed tweens whose
  // originals an effect ended early.
  internal static void Tick()
  {
    if (!_active)
    {
      if (ReplaySessionService.IsTimelinePlayingUnpaused() && ADOBase.conductor != null)
        ResumedTweenDeadlines.Tick(ADOBase.conductor.songposition_minusi);
      return;
    }
    if (_syncPending)
    {
      // The grab's own frame still runs ADOFAI's effects and DOTween on the time taken before
      // the pause; anything written now could be written over before it is drawn.
      if (Time.frameCount <= _grabFrame)
        return;
      SyncToGrab();
      _shown = double.NaN;
    }
    if (double.IsNaN(_target) || _target == _shown)
      return;

    double target = Math.Max(0d, _target);
    _timeline.MoveTo(target);
    FloorIconRefresh.Refresh();
    MovePlanets(target);
    if (_timeline.Camera != null)
      _timeline.Camera.Apply(target);
    else
      SnapCamera();
    _timeline.Scroll?.Apply(target);
    _shown = _target;
  }

  private static void MovePlanets(double songPosition)
  {
    if (_planetsOrbitLastFloor)
      RefreshPlanetAngles(songPosition);
    else
      PlacePlanets(Math.Min(songPosition, _planetLimit));
  }

  // On the clear screen the planet the last hit set orbiting goes around the last floor by the song
  // position (scrPlanet.Update), so setting the position is enough.
  private static void RefreshPlanetAngles(double songPosition)
  {
    scrConductor conductor = ADOBase.conductor;
    scrPlayerManager players = ADOBase.playerManager;
    if (conductor == null || players == null || players.players == null)
      return;
    conductor.songposition_minusi = songPosition;
    foreach (scrPlayer player in players.players)
    {
      scrPlanet planet = player != null && player.planetarySystem != null ? player.planetarySystem.chosenPlanet : null;
      if (planet != null)
        planet.Update_RefreshAngles();
    }
  }

  // The clear screen at a song position, for a handoff there: what the timeline holds, the camera
  // and scroll, and the planets' angle. Without a drag that showed the position, the scene played
  // on since the last write, so everything is written again (resync).
  internal static void ShowClearScreen(ReplayTimeline timeline, double songPosition, bool resync)
  {
    ReplayTimeline previous = _timeline;
    _timeline = timeline;
    try
    {
      if (resync)
        timeline.ResyncTo(songPosition);
      else
        timeline.MoveTo(songPosition);
      RefreshPlanetAngles(songPosition);
      if (timeline.Camera != null)
        timeline.Camera.Apply(songPosition);
      else
        SnapCamera();
      timeline.Scroll?.Apply(songPosition);
    }
    finally
    {
      _timeline = previous ?? timeline;
    }
  }

  // Shows exactly this song position, as the last frame of a drag would, for a handoff that lets
  // ADOFAI play on from it. False when the planets cannot be placed here without ADOFAI's own scrub
  // (more than two planets, dummies, multiplayer), which a handoff does not cover.
  internal static bool ShowForHandoff(ReplayTimeline timeline, double songPosition, out int floor)
  {
    floor = -1;
    List<scrFloor> floors = ADOBase.lm?.listFloors;
    scrPlayerManager players = ADOBase.playerManager;
    if (timeline == null || floors == null || floors.Count < 2 || players?.players == null)
      return false;
    floor = LastFloorAtOrBefore(floors, songPosition);
    if (!CanPlaceDirectly(floors, floor, players.players.Length))
      return false;
    ReplayTimeline previous = _timeline;
    _timeline = timeline;
    try
    {
      timeline.MoveTo(songPosition);
      _planetFloor = -1;
      PlacePlanets(songPosition);
      if (timeline.Camera != null)
        timeline.Camera.Apply(songPosition);
      else
        SnapCamera();
      timeline.Scroll?.Apply(songPosition);
    }
    finally
    {
      _timeline = previous ?? timeline;
    }
    return true;
  }

  // The planets' tails, cores and sparks live in world space and stop with the game while it is
  // paused: moved to the drag's position, a planet would leave them where the drag began.
  private static void ClearPlanetParticles()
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
        if (planets[i] == null || planets[i].planetRenderer == null)
          continue;
        try
        {
          planets[i].planetRenderer.ClearParticles();
        }
        catch (NullReferenceException)
        {
          // A planet missing one of its particle systems is left as it is.
        }
      }
    }
  }

  // Puts the planets where they are at this song position, as if every floor before it was hit on time.
  private static void PlacePlanets(double songPosition)
  {
    List<scrFloor> floors = ADOBase.lm?.listFloors;
    scrConductor conductor = ADOBase.conductor;
    scrPlayerManager players = ADOBase.playerManager;
    if (floors == null || floors.Count < 2 || conductor == null || players == null || players.players == null)
      return;

    int floor = LastFloorAtOrBefore(floors, songPosition);
    conductor.songposition_minusi = songPosition;
    bool direct = CanPlaceDirectly(floors, floor, players.players.Length);
    foreach (scrPlayer player in players.players)
    {
      if (player == null || player.planetarySystem == null)
        continue;
      player.lastHit = floors[floor].entryTime;
      if (floor != _planetFloor)
      {
        if (direct)
          PlaceOnFloor(player.planetarySystem, floors, floor);
        else
          player.planetarySystem.ScrubToFloorNumber(floor, null, movePos: true, doingRevive: false);
        MoveToLanding(player.planetarySystem.chosenPlanet, floors[floor], floor);
      }
      player.planetarySystem.chosenPlanet?.Update_RefreshAngles();
    }
    if (floor != _planetFloor)
      UpdateLighting(floors, floor);
    _planetFloor = floor;
  }

  // ADOFAI's own scrub puts the planet where the floor started; on a moving track it landed where the
  // floor was at that moment, which the bake recorded.
  private static void MoveToLanding(scrPlanet planet, scrFloor floor, int index)
  {
    Vector3[] landings = _timeline?.LandingPositions;
    if (planet == null || floor == null || floor.stickToFloor || landings == null || index >= landings.Length)
      return;
    Vector3 position = landings[index];
    planet.transform.position = position;
    planet.storedPosition = position;
  }

  private static readonly Action<scrPlanet, double> SetSnappedLastAngle = PlanetAngleSetter("snappedLastAngle");
  private static readonly Action<scrPlanet, double> SetTargetExitAngle = PlanetAngleSetter("targetExitAngle");
  private static List<scrFloor> _scannedFloors;
  private static int _firstMultiPlanetFloor;

  // ScrubToFloorNumber walks every floor up to the target and builds two lists per floor to clear
  // multi-planet dummies, about 1 MB of garbage near the end of a long level, on each floor change
  // of a drag. With two planets and no dummies, the planet state it sets is computed here directly.
  private static bool CanPlaceDirectly(List<scrFloor> floors, int floor, int playerCount)
  {
    scrController controller = ADOBase.controller;
    if (SetSnappedLastAngle == null || SetTargetExitAngle == null || controller == null || playerCount != 1)
      return false;
    if ((controller.dummyPlanets?.Count ?? 0) != 0 || (controller.multiPlanetLines?.Count ?? 0) != 0)
      return false;
    if (!ReferenceEquals(_scannedFloors, floors))
    {
      _scannedFloors = floors;
      _firstMultiPlanetFloor = int.MaxValue;
      for (int i = 0; i < floors.Count; i++)
      {
        if (floors[i] != null && floors[i].numPlanets != 2)
        {
          _firstMultiPlanetFloor = i;
          break;
        }
      }
    }
    return floor < _firstMultiPlanetFloor;
  }

  // What PlanetarySystem.ScrubToFloorNumber(floor) and scrPlanet.ScrubToFloorNumber do for two
  // planets, without the windback and the dummy cleanup.
  private static void PlaceOnFloor(PlanetarySystem system, List<scrFloor> floors, int floorNum)
  {
    scrController controller = ADOBase.controller;
    // With two planets every floor passes the turn to the other one.
    scrPlanet planet = system.planetList[floorNum % 2];
    scrFloor floor = floors[floorNum];
    system.chosenPlanet = planet;
    planet.currfloor = floor;
    controller.currentSeqID = floorNum;
    if (!planet.dummyPlanets && planet.planetRenderer != null)
      planet.planetRenderer.ringComp.Switch(chosen: true);
    planet.transform.position = floor.stickToFloor ? floor.transform.position : floor.startPos;
    double direction = floor.isCCW ? -1d : 1d;
    double snapped = floor.entryangle + scrMisc.GetInverseAnglePerBeatMultiplanet(floor.numPlanets) * direction;
    SetSnappedLastAngle(planet, snapped);
    system.isCW = !floor.isCCW;
    system.speed = floor.speed;
    controller.rotationEase = floor.planetEase;
    SetTargetExitAngle(planet, snapped + floor.angleLength * direction);
    planet.storedPosition = floor.transform.position;
    planet.Update_RefreshAngles();
    planet.HandlePause(floor, planet);
  }

  private static Action<scrPlanet, double> PlanetAngleSetter(string property)
  {
    try
    {
      return (Action<scrPlanet, double>)
        Delegate.CreateDelegate(
          typeof(Action<scrPlanet, double>),
          HarmonyLib.AccessTools.PropertySetter(typeof(scrPlanet), property)
        );
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("ReplayScrubPreview " + property, exception);
      return null;
    }
  }

  // Floors up to the planet's floor show as hit; only the floors between the old and new one change.
  private static void UpdateLighting(List<scrFloor> floors, int floor)
  {
    int tileFlashStyle = scrVfx.instance != null ? (int)scrVfx.instance.tileFlashStyle : -1;
    int from = _litFloor < 0 ? 0 : Math.Min(_litFloor, floor);
    int to = _litFloor < 0 ? floors.Count - 1 : Math.Max(_litFloor, floor);
    for (int i = from; i <= to && i < floors.Count; i++)
    {
      scrFloor current = floors[i];
      if (current == null)
        continue;
      bool lit = current.seqID <= floor;
      current.hasLit = lit;
      if (current.topGlow != null)
      {
        bool glow = ReplaySessionService.ShouldTimelineTopGlowBeActive(lit, tileFlashStyle);
        if (current.topGlow.gameObject.activeSelf != glow)
          current.topGlow.gameObject.SetActive(glow);
      }
    }
    _litFloor = floor;
  }

  // The camera eases toward the planet after each hit while playing; jump to it instead.
  private static void SnapCamera()
  {
    scrController controller = ADOBase.controller;
    scrCamera camera = controller != null ? controller.camy : null;
    scrPlanet planet = controller != null ? controller.chosenPlanet : null;
    if (camera == null || !camera.followMode || planet == null)
      return;
    Vector2 planetPosition = planet.transform.position;
    camera.topos = planetPosition;
    camera.frompos = planetPosition + camera.offset + camera.holdOffset;
    camera.pos = camera.frompos;
    camera.transform.localPosition = camera.pos + camera.shake;
  }

  internal static int LastFloorAtOrBefore(List<scrFloor> floors, double songPosition)
  {
    int low = 1;
    int high = floors.Count - 2;
    if (high < low)
      return Math.Max(0, Math.Min(floors.Count - 1, low));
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
}
