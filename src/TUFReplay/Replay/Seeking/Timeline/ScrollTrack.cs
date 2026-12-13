using System;
using System.Collections.Generic;
using UnityEngine;

namespace TUFReplay.Replay.Seeking.Timeline;

// The screen scroll offset at any song position. ScreenScroll adds speed × frame time every frame
// and starts again from zero whenever it is switched on, so the offset is the sum of the speeds
// over the time since the last switch-on. The speed is set per real second times the pitch, so per
// song second it is the set speed over the pitch.
internal sealed class ScrollTrack
{
  private readonly List<double> _times = new List<double>();
  private readonly List<bool> _enabled = new List<bool>();
  private readonly List<Vector2> _speed = new List<Vector2>();
  private readonly List<Vector2> _offsetAtStart = new List<Vector2>();
  private readonly double _pitch;

  internal ScrollTrack(double pitch, bool enabled, Vector2 speed)
  {
    _pitch = pitch;
    Add(double.NegativeInfinity, enabled, speed);
  }

  internal int Count => _times.Count;

  // The scroll's switch and speed right after an effect at this song position.
  internal void Add(double time, bool enabled, Vector2 speed)
  {
    int last = _times.Count - 1;
    Vector2 offset = Vector2.zero;
    if (last >= 0)
    {
      if (_enabled[last] == enabled && _speed[last] == speed)
        return;
      // Turning on starts from zero; a speed change while on carries the offset on.
      if (enabled && _enabled[last])
        offset = OffsetAt(last, time);
    }
    _times.Add(time);
    _enabled.Add(enabled);
    _speed.Add(speed);
    _offsetAtStart.Add(offset);
  }

  internal void Apply(double songPosition)
  {
    ScreenScroll scroll = scrCamera.instance != null ? scrCamera.instance.GetComponent<ScreenScroll>() : null;
    if (scroll == null || _times.Count <= 1)
      return;
    int segment = Find(songPosition);
    if (_enabled[segment] && scroll.enabled)
      scroll.scrollOffset = OffsetAt(segment, songPosition);
  }

  private Vector2 OffsetAt(int segment, double songPosition)
  {
    if (!_enabled[segment] || double.IsNegativeInfinity(_times[segment]))
      return _offsetAtStart[segment];
    double elapsed = Math.Max(0d, songPosition - _times[segment]) / _pitch;
    return _offsetAtStart[segment] + _speed[segment] * (float)elapsed;
  }

  private int Find(double songPosition)
  {
    int low = 0;
    int high = _times.Count - 1;
    while (low < high)
    {
      int middle = low + (high - low + 1) / 2;
      if (_times[middle] <= songPosition)
        low = middle;
      else
        high = middle - 1;
    }
    return low;
  }
}
