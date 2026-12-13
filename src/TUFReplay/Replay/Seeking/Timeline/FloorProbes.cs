using System;
using System.Collections.Generic;
using UnityEngine;

namespace TUFReplay.Replay.Seeking.Timeline;

internal static class FloorProbes
{
  // RecolorTrack sets the color animation fields and the track style at once; only the colors of
  // single-color tracks and the glow are tweened.
  internal static IProbeSnapshot CaptureRecolor(ffxRecolorFloorPlus effect)
  {
    List<scrFloor> floors = ADOBase.lm?.listFloors;
    if (floors == null)
      return null;
    int first = Math.Max(0, Math.Min(effect.start, effect.end));
    int last = Math.Min(floors.Count - 1, Math.Max(effect.start, effect.end));
    int step = 1 + Math.Max(0, effect.gapLength);
    if (first > last)
      return null;

    int capacity = (last - first) / step + 1;
    var targets = new scrFloor[capacity];
    var states = new FloorStyle[capacity];
    int count = 0;
    for (int i = first; i <= last; i += step)
    {
      scrFloor floor = floors[i];
      if (floor == null)
        continue;
      targets[count] = floor;
      states[count] = FloorStyle.Read(floor);
      count++;
    }
    return new TargetsSnapshot<scrFloor, FloorStyle>(targets, states, count, FloorStyle.Apply);
  }

  // AnimateTrack's appear and disappear move their own floor at once in some modes, and the
  // disappear modes push it back in the draw order, relative to where it was.
  internal static IProbeSnapshot CaptureOwnFloor(scrFloor floor)
  {
    if (floor == null)
      return null;
    return new TargetsSnapshot<scrFloor, FloorShape>(
      new[] { floor },
      new[] { FloorShape.Read(floor) },
      1,
      FloorShape.Apply
    );
  }

  private readonly struct FloorStyle : IEquatable<FloorStyle>
  {
    private readonly TrackColorType _type;
    private readonly int _typeStart;
    private readonly Color _color1;
    private readonly Color _color2;
    private readonly float _animDuration;
    private readonly TrackColorPulse _pulse;
    private readonly float _pulseLength;
    private readonly float _timeOffset;
    private readonly int _styleNum;
    private readonly Texture2D _texture;
    private readonly float _textureScale;

    private FloorStyle(scrFloor floor)
    {
      _type = floor.specialColorType;
      _typeStart = floor.specialColorTypeStart;
      _color1 = floor.specialColor1;
      _color2 = floor.specialColor2;
      _animDuration = floor.specialAnimDuration;
      _pulse = floor.specialColorPulse;
      _pulseLength = floor.specialPulseLength;
      _timeOffset = floor.specialTimeOffset;
      _styleNum = floor.styleNum;
      _texture = floor.customTexture;
      _textureScale = floor.customTextureScale;
    }

    internal static FloorStyle Read(scrFloor floor) => new FloorStyle(floor);

    public bool Equals(FloorStyle other) =>
      _type == other._type
      && _typeStart == other._typeStart
      && _color1 == other._color1
      && _color2 == other._color2
      && _animDuration == other._animDuration
      && _pulse == other._pulse
      && _pulseLength == other._pulseLength
      && _timeOffset == other._timeOffset
      && _styleNum == other._styleNum
      && ReferenceEquals(_texture, other._texture)
      && _textureScale == other._textureScale;

    public override bool Equals(object obj) => obj is FloorStyle other && Equals(other);

    public override int GetHashCode() => _styleNum;

    internal static void Apply(scrFloor floor, FloorStyle state)
    {
      floor.specialColorType = state._type;
      floor.specialColorTypeStart = state._typeStart;
      floor.specialColor1 = state._color1;
      floor.specialColor2 = state._color2;
      floor.specialAnimDuration = state._animDuration;
      floor.specialColorPulse = state._pulse;
      floor.specialPulseLength = state._pulseLength;
      floor.specialTimeOffset = state._timeOffset;
      bool styleChanged =
        floor.styleNum != state._styleNum
        || floor.customTexture != state._texture
        || floor.customTextureScale != state._textureScale;
      floor.customTexture = state._texture;
      floor.customTextureScale = state._textureScale;
      floor.styleNum = state._styleNum;
      if (styleChanged && state._styleNum >= 0)
        floor.SetTrackStyle((TrackStyle)state._styleNum);
    }
  }

  private readonly struct FloorShape : IEquatable<FloorShape>
  {
    private readonly Vector3 _position;
    private readonly Vector3 _rotation;
    private readonly Vector3 _scale;
    private readonly float _opacity;
    private readonly int _sortingOrder;
    private readonly float _extendAnim;

    private FloorShape(scrFloor floor)
    {
      Transform transform = floor.transform;
      _position = transform.position;
      // The rotation tweens keep their state here, not normalized; restoring eulerAngles would
      // make the next rotation take the long way round.
      _rotation = floor.tweenRot;
      _scale = transform.localScale;
      _opacity = floor.opacity;
      _sortingOrder = floor.floorRenderer != null ? floor.floorRenderer.sortingOrder : 0;
      _extendAnim = floor.extendAnim;
    }

    internal static FloorShape Read(scrFloor floor) => new FloorShape(floor);

    public bool Equals(FloorShape other) =>
      _position == other._position
      && _rotation == other._rotation
      && _scale == other._scale
      && _opacity == other._opacity
      && _sortingOrder == other._sortingOrder
      && _extendAnim == other._extendAnim;

    public override bool Equals(object obj) => obj is FloorShape other && Equals(other);

    public override int GetHashCode() => _sortingOrder;

    internal static void Apply(scrFloor floor, FloorShape state)
    {
      Transform transform = floor.transform;
      transform.position = state._position;
      floor.tweenRot = state._rotation;
      transform.eulerAngles = state._rotation;
      transform.localScale = state._scale;
      floor.opacity = state._opacity;
      floor.extendAnim = state._extendAnim;
      if (floor.floorRenderer != null && floor.floorRenderer.sortingOrder != state._sortingOrder)
        floor.SetSortingOrder(state._sortingOrder);
    }
  }
}
