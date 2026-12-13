using System.Collections.Generic;
using DG.Tweening;

namespace TUFReplay.Replay.Seeking.Timeline;

// Where ADOFAI keeps a tween that a later effect looks up to end it (a floor's moveTweens entry,
// the filter's entry in scrVfxPlus.filterTween). Putting a handoff's live copy there lets the
// later effect complete or kill it exactly as it would have the original.
internal abstract class TweenSlot
{
  internal abstract void Put(Tween tween);
}

// A static field such as ffxCameraPlus.zoomTween, shared by every event of that kind.
internal sealed class StaticFieldTweenSlot : TweenSlot
{
  private readonly System.Reflection.FieldInfo _field;

  internal StaticFieldTweenSlot(System.Reflection.FieldInfo field) => _field = field;

  internal override void Put(Tween tween) => _field.SetValue(null, tween);
}

// A field of one object, such as a planet's scaleTween.
internal sealed class SetterTweenSlot : TweenSlot
{
  private readonly System.Action<Tween> _set;

  internal SetterTweenSlot(System.Action<Tween> set) => _set = set;

  internal override void Put(Tween tween) => _set(tween);
}

internal sealed class DictionaryTweenSlot<TKey> : TweenSlot
{
  private readonly Dictionary<TKey, Tween> _owner;
  private readonly TKey _key;

  internal DictionaryTweenSlot(Dictionary<TKey, Tween> owner, TKey key)
  {
    _owner = owner;
    _key = key;
  }

  internal override void Put(Tween tween)
  {
    if (_owner != null)
      _owner[_key] = tween;
  }
}
