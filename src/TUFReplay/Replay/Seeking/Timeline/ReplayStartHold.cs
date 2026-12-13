using System;
using System.Collections.Generic;
using System.Globalization;
using TUFReplay.Replay.Sessions;
using TUFReplay.Replay.Timeline;
using UnityEngine;

namespace TUFReplay.Replay.Seeking.Timeline;

// Bakes the level's timeline while a replay starts, so the first drag of the timeline needs no
// wait. The editor screen is frozen behind a still of itself, the replay's level start runs and is
// paused at once, and the bake runs a slice per frame while the notification shows its progress.
// When the bake is done and ADOFAI has focus, the notification disappears, the level restarts at
// the recorded start tile and the still comes down in the same frame, so screen recordings see
// only the replay.
internal static class ReplayStartHold
{
  // Frames stay near 30 per second while baking: the slice gets what is left of 1/30 s after the
  // rest of the frame.
  private const double TargetFrameMs = 1000d / 30d;
  private const double MinSliceMs = 4d;
  private const double MaxSliceMs = 28d;

  private enum Phase
  {
    None,
    Covering,
    Baking,
    Ready,
  }

  private static Phase _phase;
  private static TimelineBake _bake;
  private static bool _starting;
  private static bool _bakeBegun;
  private static double _lastSliceMs;
  private static Camera[] _disabledCameras;

  // The bar never goes back, even when a stage takes less than expected.
  private static float _shown;
  private static int _units;
  private static readonly double[] Measured = new double[StartPace.PartCount];
  private static int _announcedFrame = -1;
  private static bool _waitingShown;

  internal static bool Active => _phase != Phase.None;

  // Set around the scene resets of the hold; see ReplayScrubPreviewPatches.
  internal static bool SkipAssetReload { get; private set; }
  internal static bool Ready => _phase == Phase.Ready;

  // Opening a level loads its song and custom hitsounds in the background. Starting the replay's
  // level before that is done starts a second load of the same files, which fails adding them
  // twice (AudioManager.FindOrLoadAudioClipExternal); the hold waits for the first load.
  internal static bool LevelSoundsReady()
  {
    scnGame level = ADOBase.customLevel;
    AudioManager audio = AudioManager.Instance;
    if (level == null || level.levelData == null || audio == null || audio.audioLib == null)
      return true;
    string song = level.levelData.songFilename;
    if (
      !string.IsNullOrEmpty(song)
      && !ADOBase.isInternalLevel
      && !ADOBase.isBundleLevel
      && !audio.audioLib.ContainsKey(System.IO.Path.GetFileName(song) + "*external")
    )
      return false;
    List<ADOFAI.LevelEvent> events = level.events;
    for (int i = 0; i < events.Count; i++)
    {
      ADOFAI.LevelEvent levelEvent = events[i];
      if (levelEvent == null || levelEvent.eventType != ADOFAI.LevelEventType.PlaySound)
        continue;
      string sound = levelEvent.GetString("hitsound");
      if (string.IsNullOrEmpty(sound) || Enum.IsDefined(typeof(HitSound), sound))
        continue;
      if (!audio.audioLib.ContainsKey(sound + "*external"))
        return false;
    }
    return true;
  }

  // Freezes the screen, then runs startLevel at the end of this frame and pauses the game right
  // after it. startLevel starts the replay's level and returns whether it did.
  internal static void Begin(Func<bool> startLevel)
  {
    Abort();
    _phase = Phase.Covering;
    // The still must not contain the notification, which keeps drawing above it.
    ReplayTimelineHud.ResetNotification();
    ReplaySeekCurtain.HoldThen(() => StartCovered(startLevel));
  }

  private static void StartCovered(Func<bool> startLevel)
  {
    if (_phase != Phase.Covering)
      return;
    _shown = 0f;
    _units = 0;
    _announcedFrame = -1;
    _waitingShown = false;
    Array.Clear(Measured, 0, Measured.Length);
    ShowProgress(Text.Loading, 0f);
    _starting = true;
    bool started;
    try
    {
      started = startLevel();
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("ReplayStartHold.Start", exception);
      _starting = false;
      Abort();
      return;
    }
    _starting = false;
    if (_phase != Phase.Covering)
      return;
    if (!started)
    {
      Abort();
      return;
    }
    if (!ReplaySessionService.TryPauseForStartHold())
    {
      // The replay has already begun; let it play rather than hold it.
      Main.Instance?.Log("[ReplayStartHold] ADOFAI could not be paused; the replay starts without a timeline.");
      Abort();
      return;
    }
    _phase = Phase.Baking;
    _bakeBegun = false;
    _lastSliceMs = 0d;
    DisableCameras();
  }

  // The still covers the whole screen, so drawing the scene behind it only takes time from the
  // bake. The notification and the still are overlay canvases and draw without a camera.
  private static void DisableCameras()
  {
    RestoreCameras();
    Camera[] cameras = Camera.allCameras;
    int count = 0;
    for (int i = 0; i < cameras.Length; i++)
    {
      if (cameras[i] != null && cameras[i].enabled)
      {
        cameras[i].enabled = false;
        cameras[count++] = cameras[i];
      }
    }
    Array.Resize(ref cameras, count);
    _disabledCameras = cameras;
  }

  private static void RestoreCameras()
  {
    Camera[] cameras = _disabledCameras;
    _disabledCameras = null;
    if (cameras == null)
      return;
    for (int i = 0; i < cameras.Length; i++)
    {
      if (cameras[i] != null)
        cameras[i].enabled = true;
    }
  }

  // Runs one slice of the bake and updates the notification. Called every frame while active.
  internal static void Tick()
  {
    // A key that resumes ADOFAI would start the level under the still; hold it again.
    if ((_phase == Phase.Baking || _phase == Phase.Ready) && ADOBase.controller != null && !ADOBase.controller.paused)
      ReplaySessionService.TryPauseForStartHold();
    if (_phase != Phase.Baking)
      return;

    if (!_bakeBegun)
    {
      _bakeBegun = true;
      SkipAssetReload = true;
      try
      {
        _bake = TimelineBake.Begin();
      }
      finally
      {
        SkipAssetReload = false;
      }
      if (_bake == null)
      {
        FinishBake(null);
        return;
      }
      _units = Math.Max(1, _bake.WorkCount);
      ShowProgress(Text.Effects(0, _bake.EffectCount), 0f);
      return;
    }

    double frameMs = Time.unscaledDeltaTime * 1000d;
    double budget = Math.Max(MinSliceMs, Math.Min(MaxSliceMs, TargetFrameMs - Math.Max(0d, frameMs - _lastSliceMs)));
    long start = System.Diagnostics.Stopwatch.GetTimestamp();
    bool done = _bake.Step(budget);
    _lastSliceMs =
      (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000d / System.Diagnostics.Stopwatch.Frequency;
    if (done)
    {
      FinishBake(_bake);
      return;
    }
    ShowProgress(StageText(_bake), Bar(_bake));
  }

  // Shown while the bake is done and ADOFAI waits for focus.
  internal static void ShowWaitingForFocus()
  {
    if (_phase != Phase.Ready)
      return;
    _waitingShown = true;
    _announcedFrame = -1;
    ReplayTimelineHud.ShowReplayPreparationNotification(Text.ReadyTitle, Text.ReadyMessage);
  }

  // The restart that starts the replay holds up one frame. Before it, one frame shows that the
  // replay is starting; returns true while that frame has not been drawn, and the release must wait.
  // After the focus message the release goes at once: the message already says what comes next.
  internal static bool AnnounceRelease()
  {
    if (_phase != Phase.Ready || _waitingShown)
      return false;
    if (_announcedFrame < 0)
    {
      _announcedFrame = Time.frameCount;
      ShowProgress(Text.Starting, Math.Max(_shown, StartPace.Before(StartPace.Starting, _units)));
      return true;
    }
    return Time.frameCount == _announcedFrame;
  }

  // Starts the replay from its start tile. The notification and the still go in the same frame as
  // the restart, before anything of the replay is drawn.
  internal static bool TryRelease(int startTile)
  {
    if (_phase != Phase.Ready)
      return false;
    _phase = Phase.None;
    ReplayTimelineHud.HideReplayPreparationNotification();
    RestoreCameras();
    bool begun;
    SkipAssetReload = true;
    long start = System.Diagnostics.Stopwatch.GetTimestamp();
    try
    {
      begun = ReplaySessionService.TryBeginFromStartHold(startTile);
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("ReplayStartHold.Release", exception);
      begun = false;
    }
    finally
    {
      SkipAssetReload = false;
    }
    ReplaySeekCurtain.Hide();
    if (begun)
    {
      // Everything before ran paused, and paused, ADOFAI moves a floor's opacity to its body but not
      // to its icon while still noting it as shown; the restart then finds nothing changed and
      // leaves twirl and speed icons drawn over floors that have not appeared yet.
      FloorIconRefresh.RedrawAllFloors(ADOBase.lm?.listFloors);
      FloorIconRefresh.PushAllIcons(ADOBase.lm?.listFloors);
      Measured[StartPace.Starting] =
        (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000d / System.Diagnostics.Stopwatch.Frequency;
      Learn();
    }
    return begun;
  }

  // Stops the hold; the replay context going away calls it. The context is also replaced while the
  // replay's level starts, which is part of the hold and must not stop it.
  internal static void OnReplayCleared()
  {
    if (!_starting)
      Abort();
  }

  internal static void Abort()
  {
    if (_phase == Phase.None)
      return;
    _phase = Phase.None;
    _bake?.Abort();
    _bake = null;
    RestoreCameras();
    ReplaySeekCurtain.Hide();
    ReplayTimelineHud.HideReplayPreparationNotification();
  }

  private static void FinishBake(TimelineBake bake)
  {
    _bake = null;
    ReplayTimeline timeline = bake?.Result;
    if (timeline != null)
    {
      ReplayTimelineStore.Set(timeline);
      Measured[StartPace.Effects] = bake.StageMilliseconds(TimelineBake.Stage.Effects);
      Measured[StartPace.Indexing] = bake.StageMilliseconds(TimelineBake.Stage.Indexing);
      Measured[StartPace.Collecting] = bake.StageMilliseconds(TimelineBake.Stage.Collecting);
      Measured[StartPace.Rewinding] = bake.StageMilliseconds(TimelineBake.Stage.Rewinding);
    }
    else
    {
      ReplayTimelineStore.MarkFailed();
      _units = 0;
    }
    _phase = Phase.Ready;
    ShowProgress(Text.Starting, Math.Max(_shown, StartPace.Before(StartPace.Starting, _units)));
  }

  // The time spent over the time expected, so the bar moves at an even speed whichever stage is
  // slow. Stages that cannot tell how far they are move by time, short of their end.
  private static float Bar(TimelineBake bake)
  {
    int part = StartPace.PartOf(bake.Current);
    double fraction;
    switch (bake.Current)
    {
      case TimelineBake.Stage.Effects:
      case TimelineBake.Stage.Rewinding:
        fraction = bake.StageFraction;
        break;
      case TimelineBake.Stage.Indexing:
        double expected = StartPace.Expected(part, _units);
        fraction = expected > 0d ? Math.Min(0.95d, bake.StageMilliseconds(bake.Current) / expected) : 0d;
        break;
      default:
        fraction = 0d;
        break;
    }
    float bar = StartPace.At(part, fraction, _units);
    _shown = Math.Max(_shown, bar);
    return _shown;
  }

  private static void Learn()
  {
    if (_units > 0)
      StartPace.Learn(Measured, _units);
  }

  private static string StageText(TimelineBake bake)
  {
    switch (bake.Current)
    {
      case TimelineBake.Stage.Effects:
        return Text.Effects(bake.EffectsDone, bake.EffectCount);
      case TimelineBake.Stage.Indexing:
        return Text.Indexing;
      case TimelineBake.Stage.Collecting:
        return Text.Collecting;
      default:
        return Text.Rewinding;
    }
  }

  private static void ShowProgress(string message, float progress) =>
    ReplayTimelineHud.ShowReplayPreparationProgress(Text.PreparingTitle, message, progress);

  private static class Text
  {
    private static bool Korean => RDString.language == SystemLanguage.Korean;

    internal static string PreparingTitle => Korean ? "리플레이 준비 중" : "Preparing replay";
    internal static string Loading => Korean ? "레벨을 여는 중" : "Opening the level";
    internal static string Indexing => Korean ? "타임라인을 만드는 중" : "Building the timeline";
    internal static string Collecting => Korean ? "메모리를 정리하는 중" : "Freeing memory";
    internal static string Rewinding => Korean ? "레벨을 처음 상태로 되돌리는 중" : "Rewinding the level";
    internal static string Starting => Korean ? "리플레이를 시작하는 중" : "Starting the replay";
    internal static string ReadyTitle => Korean ? "리플레이 준비 완료" : "Replay ready";

    internal static string ReadyMessage =>
      Korean ? "ADOFAI 창을 클릭하면 리플레이가 시작돼요." : "Click the ADOFAI window to start the replay.";

    internal static string Effects(int done, int total)
    {
      string counts =
        done.ToString("N0", CultureInfo.InvariantCulture) + " / " + total.ToString("N0", CultureInfo.InvariantCulture);
      return (Korean ? "이펙트 기록 중 · " : "Recording effects · ") + counts;
    }
  }
}
