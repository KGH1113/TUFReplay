using System;
using System.Collections.Generic;
using UnityEngine;

namespace TUFReplay.Replay.Seeking.Timeline;

// Where the camera stands, relative to its parent, at any song position. While following the
// planet, ADOFAI restarts a straight move on every landing: from where the camera is to the planet
// plus the camera offset, over two beats at the floor's speed (scrCamera.Update, UpdateFollowCam).
// Each move starts from where the previous one had got to, so segments are added in song order as
// the bake reaches each landing and each switch of camera mode; the bake also asks it where the
// camera is, because MoveCamera reads that. Shake and the hold bob are left out.
internal sealed class CameraFollowTrack
{
  private readonly double _bpm;
  private readonly List<double> _times = new List<double>();
  private readonly List<Vector2> _from = new List<Vector2>();
  private readonly List<Vector2> _to = new List<Vector2>();
  private readonly List<double> _rate = new List<double>();
  private bool _follow;
  private Vector2 _planet;
  private Vector2 _offset;
  private float _speed = 1f;

  internal CameraFollowTrack(double bpm, bool followMode, Vector2 localPosition, Vector2 offset)
  {
    _bpm = bpm;
    _follow = followMode;
    _offset = offset;
    _planet = localPosition - offset;
    // The level start: the camera holds where it is.
    Add(double.NegativeInfinity, localPosition, localPosition, 0d);
  }

  internal int Count => _times.Count;

  // The planet's pivot; MoveCamera's switch back to following starts from it.
  internal Vector2 Planet => _planet;

  // A planet landed on a floor at this song position.
  internal void AddLanding(double time, Vector2 planet, Vector2 offset, float speed, bool movingPlatforms)
  {
    _planet = planet;
    _offset = offset;
    if (speed > 0f)
      _speed = speed;
    if (!_follow)
      return;
    Vector2 from = Evaluate(time);
    Vector2 to = planet + offset;
    // Far moves go faster when the camera follows moving platforms.
    float distance = Vector2.Distance(from, planet);
    float boost = movingPlatforms && distance > 5f ? Mathf.Min(1f, Mathf.InverseLerp(5f, 10f, distance)) * 0.5f : 0f;
    Add(time, from, to, (1d + boost) * _bpm * _speed / 120d);
  }

  // MoveCamera switched between following the planet and a fixed point.
  internal void AddModeChange(double time, bool follow, Vector2 offset)
  {
    _offset = offset;
    _follow = follow;
    if (follow)
    {
      // Back to following: ADOFAI moves the camera's parent so the camera stays put while its local
      // position becomes the planet's, then eases toward the planet plus the offset.
      Add(time, _planet, _planet + offset, _bpm * _speed / 120d);
    }
    else
    {
      // A fixed point: the parent carries the camera, which keeps only its offset.
      Add(time, offset, offset, 0d);
    }
  }

  // The camera's local position at this song position, from the segments added so far.
  internal Vector2 Evaluate(double songPosition)
  {
    int segment = Find(songPosition);
    double progress = (songPosition - _times[segment]) * _rate[segment];
    if (double.IsNaN(progress) || progress < 0d)
      progress = 0d;
    return Vector2.Lerp(_from[segment], _to[segment], (float)Math.Min(1d, progress));
  }

  // Puts the camera where it is at this song position.
  internal void Apply(double songPosition)
  {
    scrCamera camera = scrCamera.instance;
    if (camera == null || _times.Count == 0)
      return;
    Place(camera, songPosition);
    // A landing pulse in progress would stay frozen at its zoom while paused.
    camera.fromsize = camera.tosize;
  }

  internal void Place(scrCamera camera, double songPosition)
  {
    int segment = Find(songPosition);
    Vector2 local = Evaluate(songPosition);
    camera.pos = local;
    camera.frompos = local;
    camera.topos = _to[segment] - camera.offset;
    camera.timer = 0f;
    Vector3 current = camera.transform.localPosition;
    camera.transform.localPosition = new Vector3(local.x + camera.shake.x, local.y + camera.shake.y, current.z);
  }

  private void Add(double time, Vector2 from, Vector2 to, double rate)
  {
    // A later entry at the same time replaces the earlier one.
    int last = _times.Count - 1;
    if (last >= 0 && _times[last] == time)
    {
      _from[last] = from;
      _to[last] = to;
      _rate[last] = rate;
      return;
    }
    _times.Add(time);
    _from.Add(from);
    _to.Add(to);
    _rate.Add(rate);
  }

  // Last segment starting at or before the song position.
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
