using System.Collections.Generic;

namespace TUFReplay.Replay.Seeking.Timeline;

// The timeline baked for the level that is playing. It holds the floors, decorations and effect
// components of that one level start: ADOFAI's editor builds them again on every Play, so a new
// start, another level or an edit makes it stale.
internal static class ReplayTimelineStore
{
  private static ReplayTimeline _timeline;
  private static scnGame _level;
  private static List<scrFloor> _floors;
  private static int _floorCount;
  private static scnGame _failedLevel;
  private static List<scrFloor> _failedFloors;

  internal static ReplayTimeline Current => IsCurrent() ? _timeline : null;

  // True when a bake of the level now open failed, so it is not tried again on every drag.
  internal static bool FailedForCurrentLevel =>
    _failedLevel != null
    && _failedLevel == ADOBase.customLevel
    && ReferenceEquals(_failedFloors, ADOBase.lm?.listFloors);

  internal static void Set(ReplayTimeline timeline)
  {
    _timeline = timeline;
    _level = ADOBase.customLevel;
    _floors = ADOBase.lm?.listFloors;
    _floorCount = _floors?.Count ?? 0;
    _failedLevel = null;
    _failedFloors = null;
  }

  internal static void MarkFailed()
  {
    Clear();
    _failedLevel = ADOBase.customLevel;
    _failedFloors = ADOBase.lm?.listFloors;
  }

  internal static void Clear()
  {
    _timeline = null;
    _level = null;
    _floors = null;
    _floorCount = 0;
    _failedLevel = null;
    _failedFloors = null;
  }

  private static bool IsCurrent()
  {
    List<scrFloor> floors = ADOBase.lm?.listFloors;
    return _timeline != null
      && _level != null
      && _level == ADOBase.customLevel
      && floors != null
      && ReferenceEquals(floors, _floors)
      && floors.Count == _floorCount;
  }
}
