using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace TUFReplay.Replay.Seeking.Timeline;

internal static class ScreenProbes
{
  private static readonly Action<ffxSetFilterPlus, Filter, bool, float> SetFilter = ResolveSetFilter();

  private static ffxCustomBackgroundPlus _lastBackground;

  internal static void Reset() => _lastBackground = null;

  // SetFilter switches filters on and off at once (a zero-length event, or "disable others"); only
  // the intensity is tweened. The tween's setter also switches its filter on every update, so going
  // back past it must restore the switch afterwards: a timed event's own filter is always kept,
  // even when StartEffect left it as it was (the switch comes with the tween's first update).
  // Restoring goes through ADOFAI's own SetFilter, which also writes the shader parameters.
  internal static IProbeSnapshot CaptureFilters(ffxSetFilterPlus effect)
  {
    scrVfxPlus vfx = effect.vfx != null ? effect.vfx : scrVfxPlus.instance;
    if (vfx == null || vfx.filterToComp == null || vfx.filterCurrIntensity == null || SetFilter == null)
      return null;
    int count = vfx.filterToComp.Count;
    var filters = new FilterSlot[count];
    var states = new FilterState[count];
    int n = 0;
    int own = -1;
    foreach (KeyValuePair<Filter, MonoBehaviour> entry in vfx.filterToComp)
    {
      if (entry.Value == null)
        continue;
      if (entry.Key == effect.filter && effect.duration > 0f)
        own = n;
      filters[n] = new FilterSlot(effect, vfx, entry.Key, entry.Value);
      states[n] = new FilterState(
        entry.Value.enabled,
        vfx.filterCurrIntensity.TryGetValue(entry.Key, out float intensity) ? intensity : 0f
      );
      n++;
    }
    return new TargetsSnapshot<FilterSlot, FilterState>(filters, states, n, FilterState.Apply, own);
  }

  // MoveCamera switches between following the planet and a fixed point at once, moving the camera
  // parent to where the camera was; the moves after that are tweened.
  internal static IProbeSnapshot CaptureCamera()
  {
    scrCamera camera = scrCamera.instance;
    Transform parent = ADOBase.customLevel != null ? ADOBase.customLevel.camParent : null;
    if (camera == null || parent == null)
      return null;
    return new StateSnapshot<CameraState>(new CameraState(camera, parent), state => state.Apply(camera, parent));
  }

  // Flash sets its start color at once, then tweens to the end color.
  internal static IProbeSnapshot CaptureFlash()
  {
    scrCamera camera = scrCamera.instance;
    if (camera == null || camera.flashPlusRendererFg == null || camera.flashPlusRendererBg == null)
      return null;
    Material foreground = camera.flashPlusRendererFg.material;
    Material background = camera.flashPlusRendererBg.material;
    return new StateSnapshot<FlashState>(
      new FlashState(foreground.color, background.color),
      state =>
      {
        foreground.color = state.Foreground;
        background.color = state.Background;
      }
    );
  }

  internal static IProbeSnapshot CaptureBloom()
  {
    VideoBloom bloom = scrCamera.instance != null ? scrCamera.instance.GetComponent<VideoBloom>() : null;
    if (bloom == null)
      return null;
    return new StateSnapshot<BloomState>(new BloomState(bloom), state => state.Apply(bloom));
  }

  internal static IProbeSnapshot CaptureScreenScroll()
  {
    ScreenScroll scroll = scrCamera.instance != null ? scrCamera.instance.GetComponent<ScreenScroll>() : null;
    if (scroll == null)
      return null;
    return new StateSnapshot<ScrollState>(
      new ScrollState(scroll.enabled, scroll.scrollSpeed),
      state =>
      {
        // Enabling resets the offset; the offset itself is integrated per frame and not kept.
        scroll.enabled = state.Enabled;
        scroll.scrollSpeed = state.Speed;
      }
    );
  }

  internal static IProbeSnapshot CaptureScreenTile()
  {
    ScreenTile tile = scrCamera.instance != null ? scrCamera.instance.GetComponent<ScreenTile>() : null;
    if (tile == null)
      return null;
    return new StateSnapshot<TileState>(
      new TileState(tile.enabled, tile.tileX, tile.tileY),
      state =>
      {
        tile.enabled = state.Enabled;
        tile.tileX = state.X;
        tile.tileY = state.Y;
      }
    );
  }

  // SetDefaultText sets the level name and the result texts at once; its colors and the title's
  // position are tweened.
  internal static IProbeSnapshot CaptureDefaultText()
  {
    scrController controller = ADOBase.controller;
    if (controller == null)
      return null;
    return new StateSnapshot<DefaultTextState>(new DefaultTextState(controller), state => state.Apply(controller));
  }

  private readonly struct DefaultTextState : IEquatable<DefaultTextState>
  {
    private readonly string _levelName;
    private readonly string _congrats;
    private readonly string _purePerfect;

    internal DefaultTextState(scrController controller)
    {
      _levelName = controller.txtLevelName != null ? controller.txtLevelName.text : null;
      _congrats = controller.customTxtCongrats;
      _purePerfect = controller.customTxtPurePerfect;
    }

    public bool Equals(DefaultTextState other) =>
      _levelName == other._levelName && _congrats == other._congrats && _purePerfect == other._purePerfect;

    public override bool Equals(object obj) => obj is DefaultTextState other && Equals(other);

    public override int GetHashCode() => _levelName?.GetHashCode() ?? 0;

    internal void Apply(scrController controller)
    {
      if (controller == null)
        return;
      if (controller.txtLevelName != null && _levelName != null)
        controller.txtLevelName.text = _levelName;
      controller.customTxtCongrats = _congrats;
      controller.customTxtPurePerfect = _purePerfect;
    }
  }

  internal static IProbeSnapshot CaptureHallOfMirrors()
  {
    scrController controller = ADOBase.controller;
    if (controller == null)
      return null;
    return new StateSnapshot<FlagState>(
      new FlagState(controller.homEnabled),
      state =>
      {
        if (controller.homEnabled != state.Value)
          controller.EnableHallOfMirrors(state.Value);
      }
    );
  }

  // A background event sets about thirty values over many renderers but reads none, so going
  // forward runs it again, and going back runs the background event before it.
  internal static IProbeSnapshot CaptureBackground(ffxCustomBackgroundPlus effect)
  {
    var snapshot = new BackgroundSnapshot(effect, _lastBackground);
    return snapshot;
  }

  // Called after the effect ran: the next background event goes back to this one.
  internal static void AfterBackground(ffxCustomBackgroundPlus effect) => _lastBackground = effect;

  private static Action<ffxSetFilterPlus, Filter, bool, float> ResolveSetFilter()
  {
    try
    {
      return AccessTools.MethodDelegate<Action<ffxSetFilterPlus, Filter, bool, float>>(
        AccessTools.Method(typeof(ffxSetFilterPlus), "SetFilter")
      );
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("ScreenProbes.SetFilter", exception);
      return null;
    }
  }

  private sealed class BackgroundSnapshot : IProbeSnapshot
  {
    private readonly ffxCustomBackgroundPlus _effect;
    private readonly ffxCustomBackgroundPlus _previous;

    internal BackgroundSnapshot(ffxCustomBackgroundPlus effect, ffxCustomBackgroundPlus previous)
    {
      _effect = effect;
      _previous = previous;
    }

    public InstantRecord DiffTo(IProbeSnapshot after)
    {
      ffxCustomBackgroundPlus effect = _effect;
      ffxCustomBackgroundPlus previous = _previous;
      AfterBackground(effect);
      return new InstantRecord(() => Run(previous), () => Run(effect), (Action<ffxCustomBackgroundPlus>)Run);
    }

    private static void Run(ffxCustomBackgroundPlus effect)
    {
      if (effect != null)
      {
        effect.StartEffect();
        return;
      }
      scnGame level = ADOBase.customLevel;
      if (level == null)
        return;
      level.SetStartingBG();
      if (scrCamera.instance != null && scrCamera.instance.Bgcamstatic != null && level.levelData != null)
        scrCamera.instance.Bgcamstatic.backgroundColor = level.levelData.backgroundColor;
    }
  }

  // One filter of the camera, with what restoring it needs.
  internal sealed class FilterSlot
  {
    internal readonly ffxSetFilterPlus Effect;
    internal readonly scrVfxPlus Vfx;
    internal readonly Filter Filter;
    internal readonly MonoBehaviour Component;

    internal FilterSlot(ffxSetFilterPlus effect, scrVfxPlus vfx, Filter filter, MonoBehaviour component)
    {
      Effect = effect;
      Vfx = vfx;
      Filter = filter;
      Component = component;
    }

    // Slots of different snapshots are different objects; compare what they stand for.
    public override bool Equals(object obj) =>
      obj is FilterSlot other && other.Filter == Filter && other.Component == Component;

    public override int GetHashCode() => (int)Filter;
  }

  internal readonly struct FilterState : IEquatable<FilterState>
  {
    private readonly bool _enabled;
    private readonly float _intensity;

    internal FilterState(bool enabled, float intensity)
    {
      _enabled = enabled;
      _intensity = intensity;
    }

    public bool Equals(FilterState other) => _enabled == other._enabled && _intensity == other._intensity;

    public override bool Equals(object obj) => obj is FilterState other && Equals(other);

    public override int GetHashCode() => _intensity.GetHashCode();

    internal static void Apply(FilterSlot slot, FilterState state)
    {
      if (slot.Component == null)
        return;
      slot.Vfx.filterCurrIntensity.TryGetValue(slot.Filter, out float current);
      if (slot.Component.enabled == state._enabled && current == state._intensity)
        return;
      slot.Vfx.filterCurrIntensity[slot.Filter] = state._intensity;
      // Petals restarts a particle simulation on every call, so only changed filters are applied.
      if (state._enabled)
        SetFilter(slot.Effect, slot.Filter, true, state._intensity);
      else
        slot.Component.enabled = false;
    }
  }

  private readonly struct CameraState : IEquatable<CameraState>
  {
    private readonly Vector3 _parent;
    private readonly bool _followMode;
    private readonly Vector2 _topos;
    private readonly Vector2 _frompos;
    private readonly Vector2 _pos;
    private readonly float _timer;
    private readonly Vector3 _localPosition;
    private readonly CamMovementType _lastType;
    private readonly Vector2 _lastRelative;
    private readonly int _lastTileFloor;

    internal CameraState(scrCamera camera, Transform parent)
    {
      _parent = parent.position;
      _followMode = camera.followMode;
      _topos = camera.topos;
      _frompos = camera.frompos;
      _pos = camera.pos;
      _timer = camera.timer;
      _localPosition = camera.transform.localPosition;
      _lastType = camera.lastUsedMovementType;
      _lastRelative = camera.lastEventRelativePosition;
      _lastTileFloor = camera.lastTileCamFloor;
    }

    // The follow values move every frame while playing; only a switch of mode or parent counts
    // as a change made by the effect.
    public bool Equals(CameraState other) =>
      _parent == other._parent
      && _followMode == other._followMode
      && _lastType == other._lastType
      && _lastRelative == other._lastRelative
      && _lastTileFloor == other._lastTileFloor;

    public override bool Equals(object obj) => obj is CameraState other && Equals(other);

    public override int GetHashCode() => _lastTileFloor;

    internal void Apply(scrCamera camera, Transform parent)
    {
      parent.position = _parent;
      camera.followMode = _followMode;
      camera.topos = _topos;
      camera.frompos = _frompos;
      camera.pos = _pos;
      camera.timer = _timer;
      camera.transform.localPosition = _localPosition;
      camera.lastUsedMovementType = _lastType;
      camera.lastEventRelativePosition = _lastRelative;
      camera.lastTileCamFloor = _lastTileFloor;
    }
  }

  private readonly struct FlashState : IEquatable<FlashState>
  {
    internal readonly Color Foreground;
    internal readonly Color Background;

    internal FlashState(Color foreground, Color background)
    {
      Foreground = foreground;
      Background = background;
    }

    public bool Equals(FlashState other) => Foreground == other.Foreground && Background == other.Background;

    public override bool Equals(object obj) => obj is FlashState other && Equals(other);

    public override int GetHashCode() => Foreground.GetHashCode();
  }

  private readonly struct BloomState : IEquatable<BloomState>
  {
    private readonly bool _enabled;
    private readonly float _threshold;
    private readonly float _amount;
    private readonly Color _tint;

    internal BloomState(VideoBloom bloom)
    {
      _enabled = bloom.enabled;
      _threshold = bloom.Threshold;
      _amount = bloom.MasterAmount;
      _tint = bloom.Tint;
    }

    public bool Equals(BloomState other) =>
      _enabled == other._enabled && _threshold == other._threshold && _amount == other._amount && _tint == other._tint;

    public override bool Equals(object obj) => obj is BloomState other && Equals(other);

    public override int GetHashCode() => _threshold.GetHashCode();

    internal void Apply(VideoBloom bloom)
    {
      bloom.enabled = _enabled;
      bloom.Threshold = _threshold;
      bloom.MasterAmount = _amount;
      bloom.Tint = _tint;
    }
  }

  private readonly struct ScrollState : IEquatable<ScrollState>
  {
    internal readonly bool Enabled;
    internal readonly Vector2 Speed;

    internal ScrollState(bool enabled, Vector2 speed)
    {
      Enabled = enabled;
      Speed = speed;
    }

    public bool Equals(ScrollState other) => Enabled == other.Enabled && Speed == other.Speed;

    public override bool Equals(object obj) => obj is ScrollState other && Equals(other);

    public override int GetHashCode() => Speed.GetHashCode();
  }

  private readonly struct TileState : IEquatable<TileState>
  {
    internal readonly bool Enabled;
    internal readonly float X;
    internal readonly float Y;

    internal TileState(bool enabled, float x, float y)
    {
      Enabled = enabled;
      X = x;
      Y = y;
    }

    public bool Equals(TileState other) => Enabled == other.Enabled && X == other.X && Y == other.Y;

    public override bool Equals(object obj) => obj is TileState other && Equals(other);

    public override int GetHashCode() => X.GetHashCode();
  }

  private readonly struct FlagState : IEquatable<FlagState>
  {
    internal readonly bool Value;

    internal FlagState(bool value) => Value = value;

    public bool Equals(FlagState other) => Value == other.Value;

    public override bool Equals(object obj) => obj is FlagState other && Equals(other);

    public override int GetHashCode() => Value ? 1 : 0;
  }
}
