using System;
using System.Collections.Generic;

namespace TUFReplay.Replay.Seeking.Timeline;

// Changes an effect makes at once, outside DOTween. For the effect types that make them, the state
// of every object the effect targets is read before and after StartEffect, and only what changed is
// kept in an instant record. Effect types without a probe change nothing outside tweens, or are
// not covered (camera follow, screen scroll offset, particles, gameplay-fired effects).
internal static class TimelineInstantProbes
{
  // Null when the effect type has no probe.
  internal static IProbeSnapshot Capture(ffxPlusBase effect)
  {
    switch (effect)
    {
      case ffxRecolorFloorPlus recolor:
        return FloorProbes.CaptureRecolor(recolor);
      case ffxFloorAppearPlus appear:
        return FloorProbes.CaptureOwnFloor(appear.floor);
      case ffxFloorDisappearPlus disappear:
        return FloorProbes.CaptureOwnFloor(disappear.floor);
      case ffxMoveDecorationsPlus move:
        return DecorationProbes.CaptureMove(move);
      case ffxSetTextPlus setText:
        return DecorationProbes.CaptureText(setText);
      case ffxSetFilterPlus setFilter:
        return ScreenProbes.CaptureFilters(setFilter);
      case ffxCameraPlus _:
        return ScreenProbes.CaptureCamera();
      case ffxFlashPlus _:
        return ScreenProbes.CaptureFlash();
      case ffxBloomPlus _:
        return ScreenProbes.CaptureBloom();
      case ffxScreenScrollPlus _:
        return ScreenProbes.CaptureScreenScroll();
      case ffxScreenTilePlus _:
        return ScreenProbes.CaptureScreenTile();
      case ffxHallOfMirrorsPlus _:
        return ScreenProbes.CaptureHallOfMirrors();
      case ffxSetDefaultText _:
        return ScreenProbes.CaptureDefaultText();
      case ffxCustomBackgroundPlus background:
        return ScreenProbes.CaptureBackground(background);
      default:
        return null;
    }
  }

  internal static InstantRecord Diff(IProbeSnapshot before, IProbeSnapshot after) =>
    before != null && after != null ? before.DiffTo(after) : null;
}

internal interface IProbeSnapshot
{
  // Null when nothing changed between this state and the later one.
  InstantRecord DiffTo(IProbeSnapshot after);
}

// One state, restored as a whole.
internal sealed class StateSnapshot<T> : IProbeSnapshot
  where T : struct, IEquatable<T>
{
  private readonly T _state;
  private readonly Action<T> _apply;

  internal StateSnapshot(T state, Action<T> apply)
  {
    _state = state;
    _apply = apply;
  }

  public InstantRecord DiffTo(IProbeSnapshot after)
  {
    if (!(after is StateSnapshot<T> next) || _state.Equals(next._state))
      return null;
    T before = _state;
    T then = next._state;
    Action<T> apply = _apply;
    return new InstantRecord(() => apply(before), () => apply(then), apply);
  }
}

// One state per target; only the targets that changed are kept.
internal sealed class TargetsSnapshot<TTarget, TState> : IProbeSnapshot
  where TTarget : class
  where TState : struct, IEquatable<TState>
{
  private readonly TTarget[] _targets;
  private readonly TState[] _states;
  private readonly int _count;
  private readonly int _keep;
  private readonly Action<TTarget, TState> _apply;

  // keep is a target kept even when unchanged (-1 for none), so the record restores it.
  internal TargetsSnapshot(TTarget[] targets, TState[] states, int count, Action<TTarget, TState> apply, int keep = -1)
  {
    _keep = keep;
    _targets = targets;
    _states = states;
    _count = count;
    _apply = apply;
  }

  public InstantRecord DiffTo(IProbeSnapshot after)
  {
    if (!(after is TargetsSnapshot<TTarget, TState> next) || next._count != _count)
      return null;
    List<int> changed = null;
    for (int i = 0; i < _count; i++)
    {
      // Unity objects compare by identity; probe-made targets compare by what they stand for.
      if (!Equals(_targets[i], next._targets[i]))
        return null;
      if (i != _keep && _states[i].Equals(next._states[i]))
        continue;
      (changed ??= new List<int>()).Add(i);
    }
    if (changed == null)
      return null;

    var targets = new TTarget[changed.Count];
    var before = new TState[changed.Count];
    var then = new TState[changed.Count];
    for (int i = 0; i < changed.Count; i++)
    {
      targets[i] = _targets[changed[i]];
      before[i] = _states[changed[i]];
      then[i] = next._states[changed[i]];
    }
    Action<TTarget, TState> apply = _apply;
    return new InstantRecord(
      () => ApplyAll(targets, before, apply),
      () => ApplyAll(targets, then, apply),
      apply,
      targets,
      i => ApplyOne(targets, before, apply, i)
    );
  }

  private static void ApplyAll(TTarget[] targets, TState[] states, Action<TTarget, TState> apply)
  {
    for (int i = 0; i < targets.Length; i++)
      ApplyOne(targets, states, apply, i);
  }

  private static void ApplyOne(TTarget[] targets, TState[] states, Action<TTarget, TState> apply, int i)
  {
    // A target destroyed since the bake is skipped; Unity's == sees through destroyed objects.
    if (targets[i] is UnityEngine.Object unityObject ? unityObject != null : targets[i] != null)
      apply(targets[i], states[i]);
  }
}
