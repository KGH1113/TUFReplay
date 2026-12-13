using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace TUFReplay.Replay.Seeking.Timeline;

// Runs every scheduled effect of the open level once, in song order, and records what it changes.
// Before each effect DOTween is advanced to that effect's song position, so its tweens read the same
// start values as in play, then StartEffect runs and its tweens start at once. Afterwards the scene
// is put back to the level start through the records themselves.
//
// The work is split into steps with a time budget, so a progress display keeps drawing; the game
// must stay paused between steps. Not covered yet: effects fired by judgments, decoration hitboxes
// and key presses, and the camera's follow movement.
internal sealed class TimelineBake
{
  // Long enough for every recorded tween to finish after the last effect.
  private const float DrainSeconds = 3600f;

  internal enum Stage
  {
    Effects,
    Indexing,
    Collecting,
    Rewinding,
    Done,
    Failed,
  }

  private readonly scnGame _level;
  private readonly List<scrFloor> _floors;
  private readonly double _pitch;
  private readonly List<TimelineRecord> _records = new List<TimelineRecord>(65536);
  private List<ffxPlusBase> _queue;
  private readonly VisualQuality _quality;
  private readonly VisualEffects _effects;
  private readonly Stopwatch _watch = Stopwatch.StartNew();

  private int _next;
  private double _previous;
  private Task<ReplayTimeline> _indexing;
  private int _rewindPosition = -1;
  private bool _recording;
  private bool _effectFailureLogged;
  private readonly long[] _stageTicks = new long[(int)Stage.Done];
  private readonly List<KeyValuePair<DG.Tweening.Tween, TweenRecord>> _created = new List<
    KeyValuePair<DG.Tweening.Tween, TweenRecord>
  >(64);
  private long _stageStartedAt;

  // Besides the scheduled effects, the bake walks the floor landings (for the camera) and the effects
  // the replay's judgments fire, all in song order.
  private int _nextLanding = 1;
  private List<GameplayEffect> _gameplay = new List<GameplayEffect>();
  private int _nextGameplay;
  private List<TimelineKeyInput> _keys = new List<TimelineKeyInput>();
  private int _nextKey;
  private float _bpm;
  private CameraFollowTrack _camera;
  private bool _cameraFollow;
  private ScrollTrack _scroll;
  private Vector3[] _landingPositions;

  private readonly struct GameplayEffect
  {
    internal readonly double Time;
    internal readonly ffxPlusBase Effect;

    internal GameplayEffect(double time, ffxPlusBase effect)
    {
      Time = time;
      Effect = effect;
    }
  }

  internal Stage Current { get; private set; }
  internal ReplayTimeline Result { get; private set; }
  internal int EffectsDone => _next;
  internal int EffectCount => _queue?.Count ?? 0;

  // What the effects stage walks: the scheduled effects, the landings, and the judgment and key
  // effects. The judgment effects grow as key presses fire input events.
  internal int WorkCount => (_queue?.Count ?? 0) + Math.Max(0, _floors.Count - 1) + _gameplay.Count + _keys.Count;

  // How far the current stage is, 0 to 1, where the stage can tell.
  internal float StageFraction
  {
    get
    {
      switch (Current)
      {
        case Stage.Effects:
          int count = WorkCount;
          int done = _next + Math.Max(0, _nextLanding - 1) + _nextGameplay + _nextKey;
          return count > 0 ? Math.Min(1f, (float)done / count) : 1f;
        case Stage.Rewinding:
          return Result != null && Result.RecordCount > 0 ? Result.RewindProgress(_rewindPosition) : 1f;
        case Stage.Done:
          return 1f;
        default:
          return 0f;
      }
    }
  }

  // Wall time spent in a stage so far, frames in between included.
  internal double StageMilliseconds(Stage stage)
  {
    if ((int)stage >= _stageTicks.Length)
      return 0d;
    long ticks = _stageTicks[(int)stage];
    if (Current == stage)
      ticks += _watch.ElapsedTicks - _stageStartedAt;
    return ticks * 1000d / Stopwatch.Frequency;
  }

  private void SetStage(Stage stage)
  {
    long now = _watch.ElapsedTicks;
    if ((int)Current < _stageTicks.Length)
      _stageTicks[(int)Current] += now - _stageStartedAt;
    _stageStartedAt = now;
    Current = stage;
  }

  private TimelineBake(scnGame level, List<scrFloor> floors, double pitch, VisualQuality quality, VisualEffects effects)
  {
    _level = level;
    _floors = floors;
    _pitch = pitch;
    _quality = quality;
    _effects = effects;
  }

  // Resets the scene and starts the effects at or before the level start; null when the open level
  // cannot be baked.
  internal static TimelineBake Begin()
  {
    if (!DOTweenInternals.Resolve())
      return null;

    scnGame level = ADOBase.customLevel;
    scrConductor conductor = ADOBase.conductor;
    scrController controller = ADOBase.controller;
    scrVfxPlus vfx = scrVfxPlus.instance;
    List<scrFloor> floors = ADOBase.lm != null ? ADOBase.lm.listFloors : null;
    if (
      level == null
      || conductor == null
      || controller == null
      || vfx == null
      || conductor.song == null
      || floors == null
    )
      return null;
    double pitch = conductor.song.pitch;
    if (!(pitch > 0d))
      return null;

    VisualQuality quality =
      !ADOBase.isOfficialLevel && !Persistence.forceVisualSettings ? VisualQuality.High : controller.visualQuality;
    VisualEffects effects =
      ADOBase.customLevel != null && !Persistence.forceVisualSettings ? VisualEffects.Full : controller.visualEffects;

    level.ResetScene(isResetCustomLevel: false);
    ClearStartedMarks(floors);
    var bake = new TimelineBake(level, floors, pitch, quality, effects);
    try
    {
      ScreenProbes.Reset();
      TimelineRecorder.Begin(bake._records, pitch);
      bake._recording = true;
      TimelineRecorder.Clock = 0d;
      // Starts the effects at or before the level start, as ADOFAI does while preparing.
      level.PrepVfx(0, remakeFloors: false);
      TimelineRecorder.SetCapturing(false);
      bake._queue = new List<ffxPlusBase>(vfx.effects);
      bake.PrepareTracks(conductor);
      bake._gameplay = BuildGameplayEffects(floors, conductor.bpm);
      bake._bpm = conductor.bpm;
      if (HasInputEvents(bake._queue))
        bake._keys = Sessions.ReplaySessionService.GetKeyInputsForTimeline();
      // The effects stage counts from the start, the scene reset and the preparation included.
      bake.Current = Stage.Effects;
      return bake;
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("TimelineBake.Begin", exception);
      bake.Abort();
      return null;
    }
  }

  // In the level editor ResetScene leaves every effect marked as started; ADOFAI clears the marks in
  // Play instead (FinishCustomLevelLoading). Left marked, the preparation and the bake skip every
  // effect that already ran, the level start's included (the replay's start ran them just before).
  private static void ClearStartedMarks(List<scrFloor> floors)
  {
    for (int i = 0; i < floors.Count; i++)
    {
      List<ffxPlusBase> effects = floors[i] != null ? floors[i].plusEffects : null;
      if (effects == null)
        continue;
      for (int e = 0; e < effects.Count; e++)
      {
        if (effects[e] != null)
          effects[e].triggered = false;
      }
    }
  }

  // True while the level the bake started on is still the one open.
  internal bool IsLevelCurrent =>
    _level != null && _level == ADOBase.customLevel && ReferenceEquals(_floors, ADOBase.lm?.listFloors);

  // Runs for about the given time; returns true when the bake has finished or failed.
  internal bool Step(double budgetMs)
  {
    if (Current == Stage.Done || Current == Stage.Failed)
      return true;
    if (!IsLevelCurrent)
    {
      Fail("level_changed", null);
      return true;
    }

    long deadline = Stopwatch.GetTimestamp() + (long)(budgetMs * Stopwatch.Frequency / 1000d);
    try
    {
      switch (Current)
      {
        case Stage.Effects:
          RunEffects(deadline);
          break;
        case Stage.Indexing:
          PollIndexing();
          break;
        case Stage.Collecting:
          // The bake leaves hundreds of MB of garbage (every effect's tweens and closures).
          // Collecting it here, inside the pause the bake already causes, keeps that collection
          // out of playback. It has a step of its own so the progress shows what it waits on.
          GC.Collect();
          SetStage(Stage.Rewinding);
          break;
        case Stage.Rewinding:
          if (Result.RewindToStart(ref _rewindPosition, deadline))
            Finish();
          break;
      }
    }
    catch (Exception exception)
    {
      Fail("exception", exception);
    }
    return Current == Stage.Done || Current == Stage.Failed;
  }

  // For a bake nobody waits on with a progress display.
  internal ReplayTimeline RunToCompletion()
  {
    while (!Step(double.PositiveInfinity))
    {
      if (Current == Stage.Indexing)
        _indexing?.Wait();
    }
    return Result;
  }

  internal void Abort()
  {
    if (_recording)
    {
      _recording = false;
      TimelineRecorder.End();
    }
    if (Current != Stage.Done && Current != Stage.Failed)
      SetStage(Stage.Failed);
  }

  private void PrepareTracks(scrConductor conductor)
  {
    scrCamera camera = scrCamera.instance;
    if (camera != null)
    {
      _cameraFollow = camera.followMode;
      _camera = new CameraFollowTrack(conductor.bpm, camera.followMode, camera.transform.localPosition, camera.offset);
      ScreenScroll scroll = camera.GetComponent<ScreenScroll>();
      if (scroll != null)
        _scroll = new ScrollTrack(_pitch, scroll.enabled, scroll.scrollSpeed);
    }
    _landingPositions = new Vector3[_floors.Count];
    for (int i = 0; i < _floors.Count; i++)
      _landingPositions[i] = _floors[i] != null ? _floors[i].transform.position : Vector3.zero;
  }

  // The effects the recorded judgments fire, at their song positions. A hit on a floor with
  // judgment events makes it the floor whose events count; its hit sets fire after the event's angle
  // offset (ffxPlusBase.StartEffectWithOffset), its miss sets at once (scrPlanet). Decoration hitbox
  // and key input events are not covered.
  private static List<GameplayEffect> BuildGameplayEffects(List<scrFloor> floors, float bpm)
  {
    var effects = new List<GameplayEffect>();
    bool any = false;
    for (int i = 0; i < floors.Count && !any; i++)
      any = floors[i] != null && floors[i].hasConditionalChange;
    if (!any || !(bpm > 0f))
      return effects;

    scrFloor conditional = null;
    for (int i = Math.Min(GCS.checkpointNum, floors.Count - 1); i >= 0 && conditional == null; i--)
    {
      if (floors[i] != null && floors[i].hasConditionalChange)
        conditional = floors[i];
    }

    List<TimelineGameplayHit> hits = Sessions.ReplaySessionService.GetGameplayHitsForTimeline();
    for (int i = 0; i < hits.Count; i++)
    {
      TimelineGameplayHit hit = hits[i];
      if (hit.Margin == HitMargin.TooEarly || hit.Margin == HitMargin.TooLate)
      {
        if (conditional != null)
          AddAll(
            effects,
            hit.Margin == HitMargin.TooEarly ? conditional.tooEarlyEffects : conditional.tooLateEffects,
            hit.SongPosition,
            0f
          );
        continue;
      }

      int landed = Math.Min(floors.Count - 1, Math.Max(0, hit.FloorId + 1));
      if (floors[landed] != null && floors[landed].hasConditionalChange)
        conditional = floors[landed];
      if (conditional == null)
        continue;
      HashSet<ffxPlusBase> set = hit.Margin.IsPerfect()
        ? conditional.perfectEffects
        : hit.Margin switch
        {
          HitMargin.EarlyPerfect => conditional.earlyPerfectEffects,
          HitMargin.LatePerfect => conditional.latePerfectEffects,
          HitMargin.VeryLate => conditional.veryLateEffects,
          HitMargin.VeryEarly => conditional.veryEarlyEffects,
          _ => null,
        };
      AddAll(effects, set, hit.SongPosition, bpm);
    }
    // Stable: effects of one hit keep their order.
    var ordered = new List<GameplayEffect>(effects.Count);
    ordered.AddRange(effects.OrderBy(effect => effect.Time));
    return ordered;
  }

  private static void AddAll(List<GameplayEffect> effects, HashSet<ffxPlusBase> set, double hitTime, float bpm)
  {
    if (set == null)
      return;
    foreach (ffxPlusBase effect in set)
    {
      if (effect == null)
        continue;
      // The delay is in real seconds, 60 / bpm / pitch * speed * offset / 180; in song seconds the
      // pitch drops out. ADOFAI multiplies by the floor speed here, unlike the scheduled start.
      double delay =
        bpm > 0f && effect.floor != null ? 60d / bpm * effect.floor.speed * effect.degreeOffset / 180d : 0d;
      effects.Add(new GameplayEffect(hitTime + Math.Max(0d, delay), effect));
    }
  }

  private void RunEffects(long deadline)
  {
    TimelineRecorder.SetCapturing(true);
    try
    {
      while (true)
      {
        double effectTime = _next < _queue.Count ? EffectTime(_queue[_next]) : double.PositiveInfinity;
        double landingTime = _nextLanding < _floors.Count ? LandingTime(_nextLanding) : double.PositiveInfinity;
        double gameplayTime = _nextGameplay < _gameplay.Count ? _gameplay[_nextGameplay].Time : double.PositiveInfinity;
        double keyTime = _nextKey < _keys.Count ? _keys[_nextKey].SongPosition : double.PositiveInfinity;
        if (
          double.IsPositiveInfinity(effectTime)
          && double.IsPositiveInfinity(landingTime)
          && double.IsPositiveInfinity(gameplayTime)
          && double.IsPositiveInfinity(keyTime)
        )
          break;

        if (keyTime <= landingTime && keyTime <= gameplayTime && keyTime <= effectTime)
          RunKey(_keys[_nextKey++]);
        else if (landingTime <= gameplayTime && landingTime <= effectTime)
          RunLanding(_nextLanding++, landingTime);
        else if (gameplayTime <= effectTime)
          RunGameplay(_gameplay[_nextGameplay++]);
        else
          RunEffect(_queue[_next++]);
        if (Stopwatch.GetTimestamp() >= deadline)
          return;
      }
    }
    finally
    {
      TimelineRecorder.SetCapturing(false);
    }

    TimelineRecorder.SetCapturing(true);
    TimelineRecorder.Clock = _previous;
    TimelineRecorder.Advance(DrainSeconds, double.PositiveInfinity);
    TimelineRecorder.SetCapturing(false);
    _recording = false;
    TimelineRecorder.End();

    // Sorting the records touches no Unity object, so it runs off the main thread.
    List<TimelineRecord> records = _records;
    double pitch = _pitch;
    _indexing = Task.Run(() => new ReplayTimeline(records, pitch));
    SetStage(Stage.Indexing);
  }

  // Null and already-started effects are skipped where they sit in the queue.
  private double EffectTime(ffxPlusBase effect) =>
    effect is null || effect.triggered
      ? double.NegativeInfinity
      : Math.Max(0d, effect.startTime - effect.startEffectOffset);

  private double LandingTime(int floor) => _floors[floor] != null ? _floors[floor].entryTime : double.NegativeInfinity;

  private void AdvanceTo(double time)
  {
    if (!(time > _previous))
      return;
    TimelineRecorder.Clock = time;
    TimelineRecorder.Advance((float)((time - _previous) / _pitch), time);
    _previous = time;
  }

  // A planet lands on the floor where the floor is at that moment; the camera turns toward it.
  private void RunLanding(int index, double time)
  {
    scrFloor floor = _floors[index];
    if (floor == null)
      return;
    AdvanceTo(time);
    Vector3 position = floor.transform.position;
    _landingPositions[index] = position;
    scrCamera camera = scrCamera.instance;
    if (_camera != null && camera != null)
      _camera.AddLanding(Math.Max(time, 0d), position, camera.offset, floor.speed, camera.followMovingPlatforms);
  }

  private static bool HasInputEvents(List<ffxPlusBase> queue)
  {
    for (int i = 0; i < queue.Count; i++)
    {
      if (queue[i] is ffxSetInputEventPlus)
        return true;
    }
    return false;
  }

  // A key press or release runs the "any key" input events the scheduled SetInputEvent effects have
  // set so far (scrPlayer); they start after their angle offset, like judgment events. Events bound
  // to a specific action need ADOFAI's key bindings and are not covered.
  private void RunKey(TimelineKeyInput key)
  {
    AdvanceTo(key.SongPosition);
    ffxSetInputEventPlus[][] table = ADOBase.controller != null ? ADOBase.controller.inputEventFfx : null;
    int state = key.Down ? (int)InputEventState.Down : (int)InputEventState.Up;
    if (table == null || state >= table.Length || table[state] == null || table[state].Length == 0)
      return;
    ffxSetInputEventPlus events = table[state][(int)InputEventTarget.Any];
    if (events == null || events.inputEvents == null)
      return;
    var added = new List<GameplayEffect>();
    AddAll(added, events.inputEvents, key.SongPosition, _bpm);
    foreach (GameplayEffect effect in added)
      InsertGameplay(effect);
  }

  // Keeps the pending judgment and input effects in song order.
  private void InsertGameplay(GameplayEffect effect)
  {
    int index = _gameplay.Count;
    while (index > _nextGameplay && _gameplay[index - 1].Time > effect.Time)
      index--;
    _gameplay.Insert(index, effect);
  }

  private void RunGameplay(GameplayEffect gameplay)
  {
    AdvanceTo(gameplay.Time);
    RunEffectAt(gameplay.Effect, Math.Max(_previous, gameplay.Time));
  }

  private void RunEffect(ffxPlusBase effect)
  {
    if (effect is null || effect.triggered)
      return;

    double at = Math.Max(0d, effect.startTime - effect.startEffectOffset);
    AdvanceTo(at);
    effect.triggered = true;
    if (!effect.IsAllowedByVisualSettings(_quality, _effects))
      return;
    RunEffectAt(effect, at);
  }

  // MoveCamera reads where the camera and the planet are. Nothing moves them while the bake runs
  // paused, so they are put where play would have them first.
  private void PrepareCamera(double at)
  {
    scrCamera camera = scrCamera.instance;
    scrPlanet planet = ADOBase.controller != null ? ADOBase.controller.chosenPlanet : null;
    if (camera == null || _camera == null)
      return;
    if (planet != null)
    {
      Vector2 pivot = _camera.Planet;
      Vector3 position = planet.transform.position;
      planet.transform.position = new Vector3(pivot.x, pivot.y, position.z);
      camera.furthestPlanet = planet;
    }
    _camera.Place(camera, at);
  }

  // Starts one effect and records what it changes.
  private void RunEffectAt(ffxPlusBase effect, double at)
  {
    if (effect is ffxCameraPlus)
      PrepareCamera(at);
    IProbeSnapshot prior = TimelineInstantProbes.Capture(effect);
    // Numbered before the tweens this effect creates: going forward its new state lands first and
    // they write over it; going back their start values land first and it restores what was there
    // before the effect.
    int instantSeq = prior != null ? TimelineRecorder.NextSeq() : -1;
    TimelineRecorder.MarkCreated();
    try
    {
      effect.StartEffect();
    }
    catch (Exception exception)
    {
      // One is enough to tell; a level can fail the same way thousands of times.
      if (!_effectFailureLogged)
        Main.Instance?.LogException("TimelineBake " + effect.GetType().Name, exception);
      _effectFailureLogged = true;
    }
    TimelineRecorder.CaptureCreated(_created);
    TweenSlots.Assign(effect, _created);
    _created.Clear();
    if (prior != null)
    {
      InstantRecord record = TimelineInstantProbes.Diff(prior, TimelineInstantProbes.Capture(effect));
      if (record != null)
      {
        record.Seq = instantSeq;
        record.Start = at;
        record.End = at;
        TimelineRecorder.Add(record);
      }
    }
    TrackModels(effect, at);
  }

  // Camera mode switches and scroll changes feed the models the bake builds beside the records.
  private void TrackModels(ffxPlusBase effect, double at)
  {
    scrCamera camera = scrCamera.instance;
    if (camera == null)
      return;
    if (effect is ffxCameraPlus && _camera != null && camera.followMode != _cameraFollow)
    {
      _cameraFollow = camera.followMode;
      _camera.AddModeChange(at, _cameraFollow, camera.offset);
    }
    else if (effect is ffxScreenScrollPlus && _scroll != null)
    {
      ScreenScroll scroll = camera.GetComponent<ScreenScroll>();
      if (scroll != null)
        _scroll.Add(at, scroll.enabled, scroll.scrollSpeed);
    }
  }

  private void PollIndexing()
  {
    if (_indexing == null || !_indexing.IsCompleted)
      return;
    if (_indexing.IsFaulted || _indexing.Result == null)
    {
      Fail("indexing", _indexing.Exception);
      return;
    }
    Result = _indexing.Result;
    _indexing = null;
    Result.SetCursorToEnd();
    Result.Camera = _camera != null && _camera.Count > 0 ? _camera : null;
    Result.Scroll = _scroll != null && _scroll.Count > 1 ? _scroll : null;
    Result.LandingPositions = _landingPositions;
    SetStage(Stage.Collecting);
  }

  private void Finish() => SetStage(Stage.Done);

  private void Fail(string reason, Exception exception)
  {
    if (exception != null)
      Main.Instance?.LogException("TimelineBake " + reason, exception);
    else
      Main.Instance?.Log("[TimelineBake] Stopped: " + reason);
    Abort();
    Result = null;
  }
}
