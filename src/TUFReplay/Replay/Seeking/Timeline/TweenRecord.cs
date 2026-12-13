using System;
using System.Collections.Generic;
using System.Reflection;
using DG.Tweening;
using DG.Tweening.Core;
using DG.Tweening.Plugins.Core;
using DG.Tweening.Plugins.Options;
using HarmonyLib;

namespace TUFReplay.Replay.Seeking.Timeline;

// A DOTween tween copied out at startup, when its start value is final. Evaluating it later goes
// through DOTween's own math: the values are loaded into a detached tween of the same type, which
// DOTween never updates or despawns, and Goto applies them through the original setter and
// onUpdate. Many ADOFAI effects only tween a closure variable and do the visible write in onUpdate,
// so the setter alone would show nothing.
internal abstract class TweenRecord : TimelineRecord
{
  private static readonly Dictionary<Type, Func<TweenRecord>> Factories = new Dictionary<Type, Func<TweenRecord>>();

  internal bool Captured;
  internal float Duration;
  internal float FrozenElapsed;
  internal double KillRequest = double.NaN;

  // Where ADOFAI kept the original tween, so a later effect finds the copy a handoff makes and
  // ends it as it would have ended the original; null when nothing else looks it up.
  internal TweenSlot Slot;

  internal static TweenRecord Create(Tween tween)
  {
    Type type = tween.GetType();
    if (!Factories.TryGetValue(type, out Func<TweenRecord> factory))
    {
      factory = CreateFactory(type);
      Factories[type] = factory;
    }
    return factory?.Invoke();
  }

  private static Func<TweenRecord> CreateFactory(Type tweenType)
  {
    if (!tweenType.IsGenericType || tweenType.GetGenericTypeDefinition() != typeof(TweenerCore<,,>))
      return null;
    try
    {
      Type recordType = typeof(TweenRecord<,,>).MakeGenericType(tweenType.GetGenericArguments());
      MethodInfo create = recordType.GetMethod("New", BindingFlags.Static | BindingFlags.NonPublic);
      return (Func<TweenRecord>)Delegate.CreateDelegate(typeof(Func<TweenRecord>), create);
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("TweenRecord " + tweenType, exception);
      return null;
    }
  }

  // Copies everything needed to evaluate the tween again. Called once its startup has run.
  internal abstract void Capture(Tween tween);

  // A tween that ends where it starts never changes its property. ADOFAI makes many of them,
  // for example a RecolorTrack that keeps a floor's glow, and they are not worth keeping.
  internal abstract bool IsNoOp { get; }

  internal abstract void Evaluate(float elapsed);

  // A live DOTween tween that goes on from this song position as the original would have, or null.
  internal abstract Tween ResumeAt(double songPosition, double pitch);

  // Where the tween would have ended on its own; an endless loop never does.
  internal abstract double NaturalEnd(double pitch);

  // Whether what ended the tween early in the bake completed it (Kill(true), Complete) rather than
  // stopping it where it was.
  internal abstract bool EndedComplete { get; }

  private static readonly Dictionary<System.Reflection.MethodInfo, bool> StateSwitchers =
    new Dictionary<System.Reflection.MethodInfo, bool>();

  // Setters that do more than write the value. SetFilter's tween switches its filter on or off on
  // every update, so a fade that keeps the intensity still turns the filter off (or on) in play.
  protected static bool SwitchesState(Delegate setter)
  {
    System.Reflection.MethodInfo method = setter?.Method;
    if (method == null)
      return false;
    if (!StateSwitchers.TryGetValue(method, out bool switches))
    {
      Type type = method.DeclaringType;
      switches = type == typeof(ffxSetFilterPlus) || type?.DeclaringType == typeof(ffxSetFilterPlus);
      StateSwitchers[method] = switches;
    }
    return switches;
  }

  internal override void ApplyAt(double songPosition, double pitch)
  {
    double elapsed = (songPosition - Start) / pitch;
    if (elapsed < 0d)
      elapsed = 0d;
    if (elapsed > FrozenElapsed)
      elapsed = FrozenElapsed;
    Evaluate((float)elapsed);
  }

  internal override void ApplyEnd() => Evaluate(FrozenElapsed);
}

internal sealed class TweenRecord<T1, T2, TPlugOptions> : TweenRecord
  where TPlugOptions : struct, IPlugOptions
{
  private static readonly AccessTools.FieldRef<
    TweenerCore<T1, T2, TPlugOptions>,
    ABSTweenPlugin<T1, T2, TPlugOptions>
  > PluginRef = AccessTools.FieldRefAccess<TweenerCore<T1, T2, TPlugOptions>, ABSTweenPlugin<T1, T2, TPlugOptions>>(
    "tweenPlugin"
  );

  private static TweenerCore<T1, T2, TPlugOptions> _evaluator;

  private DOGetter<T1> _getter;
  private DOSetter<T1> _setter;
  private TweenCallback _onUpdate;
  private ABSTweenPlugin<T1, T2, TPlugOptions> _plugin;
  private TPlugOptions _options;
  private T2 _startValue;
  private T2 _endValue;
  private T2 _changeValue;
  private int _loops;
  private LoopType _loopType;
  private Ease _ease;
  private EaseFunction _customEase;
  private float _overshoot;
  private float _period;

  // Only a live copy reads these; the evaluator applies values through the setter and onUpdate.
  private object _target;
  private TweenCallback _onComplete;
  private TweenCallback _onStepComplete;
  private TweenCallback _onKill;
  private float _timeScale = 1f;
  private UpdateType _updateType;
  private bool _independentUpdate;

  private static readonly DOGetter<T1> NoGetter = () => default;

  private static TweenRecord New() => new TweenRecord<T1, T2, TPlugOptions>();

  internal override void Capture(Tween tween)
  {
    var core = (TweenerCore<T1, T2, TPlugOptions>)tween;
    _setter = core.setter;
    _onUpdate = core.onUpdate;
    _plugin = PluginRef(core);
    _options = core.plugOptions;
    // Kept only where the plugin reads it while evaluating, to hold less of each effect's closures.
    _getter = NeedsGetter(_options, _plugin) ? core.getter : null;
    _startValue = CopyIfArray(core.startValue);
    _endValue = CopyIfArray(core.endValue);
    _changeValue = CopyIfArray(core.changeValue);
    Duration = DOTweenInternals.Duration(tween);
    _loops = DOTweenInternals.Loops(tween);
    _loopType = DOTweenInternals.LoopTypeRef(tween);
    _ease = DOTweenInternals.EaseType(tween);
    _customEase = DOTweenInternals.CustomEase(tween);
    _overshoot = tween.easeOvershootOrAmplitude;
    _period = tween.easePeriod;
    _target = tween.target;
    _onComplete = tween.onComplete;
    _onStepComplete = tween.onStepComplete;
    _onKill = tween.onKill;
    _timeScale = tween.timeScale;
    _updateType = DOTweenInternals.UpdateTypeRef(tween);
    _independentUpdate = DOTweenInternals.IsIndependentUpdate(tween);
    Captured = true;
  }

  // Same plugin, values, ease, options and callbacks, marked as started so DOTween neither reads the
  // property for a start value nor rolls new shake points, then moved to where the original was.
  internal override Tween ResumeAt(double songPosition, double pitch)
  {
    if (_setter == null || _plugin == null)
      return null;
    TweenerCore<T1, T2, TPlugOptions> tween = DOTween.To(_plugin, _getter ?? NoGetter, _setter, _endValue, Duration);
    if (tween == null)
      return null;
    tween.plugOptions = _options;
    tween.startValue = CopyIfArray(_startValue);
    tween.endValue = CopyIfArray(_endValue);
    tween.changeValue = CopyIfArray(_changeValue);
    DOTweenInternals.Loops(tween) = _loops;
    DOTweenInternals.LoopTypeRef(tween) = _loopType;
    DOTweenInternals.EaseType(tween) = _ease;
    DOTweenInternals.CustomEase(tween) = _customEase;
    tween.easeOvershootOrAmplitude = _overshoot;
    tween.easePeriod = _period;
    DOTweenInternals.StartupDone(tween) = true;
    DOTweenInternals.FullDuration(tween) = _loops > -1 ? Duration * _loops : float.PositiveInfinity;
    tween.timeScale = _timeScale;
    tween.onUpdate = _onUpdate;
    tween.onComplete = _onComplete;
    tween.onStepComplete = _onStepComplete;
    tween.onKill = _onKill;
    if (_target != null)
      tween.SetTarget(_target);
    if (_updateType != UpdateType.Normal || _independentUpdate)
      tween.SetUpdate(_updateType, _independentUpdate);
    double elapsed = Math.Max(0d, (songPosition - Start) / pitch);
    tween.Goto((float)elapsed, andPlay: true);
    return tween;
  }

  internal override double NaturalEnd(double pitch) =>
    _loops < 0 ? double.PositiveInfinity : Start + Duration * Math.Max(1, _loops) * pitch;

  internal override bool EndedComplete => FrozenElapsed >= Duration * Math.Max(1, _loops) - 1e-5f;

  internal override bool IsNoOp =>
    IsStandardPlugin(_plugin) && EqualityComparer<T2>.Default.Equals(_startValue, _endValue) && !SwitchesState(_setter);

  internal override void AssignChannels(TimelineChannels channels) =>
    Channel = channels.ForTween(_setter, _onUpdate, _plugin, _options);

  // DOTween's own plugins evaluate start + change * ease. ADOFAI's particle-curve plugin does not
  // (its change is end + start), so equal ends say nothing about it.
  private static bool IsStandardPlugin(object plugin) =>
    plugin != null && plugin.GetType().Namespace == "DG.Tweening.Plugins";

  // DOTween's plugins read the current value only to keep the axes or channels they do not tween.
  private static bool NeedsGetter(TPlugOptions options, object plugin)
  {
    if (!IsStandardPlugin(plugin))
      return true;
    switch (options)
    {
      case FloatOptions _:
        return false;
      case VectorOptions vector:
        return vector.axisConstraint != AxisConstraint.None;
      case ColorOptions color:
        return color.alphaOnly;
      default:
        return true;
    }
  }

  internal override void ApplyPrior()
  {
    // Position 0 of a linear one-second tween writes exactly the start value, including for a
    // zero-length tween, whose own ease jumps straight to the end.
    Load(1f, 1, LoopType.Restart, Ease.Linear, null).Goto(0f);
    Unload();
  }

  internal override void Evaluate(float elapsed)
  {
    Load(Duration, _loops, _loopType, _ease, _customEase).Goto(elapsed);
    Unload();
  }

  private TweenerCore<T1, T2, TPlugOptions> Load(
    float duration,
    int loops,
    LoopType loopType,
    Ease ease,
    EaseFunction customEase
  )
  {
    TweenerCore<T1, T2, TPlugOptions> evaluator = _evaluator ??= CreateEvaluator();
    evaluator.getter = _getter;
    evaluator.setter = _setter;
    evaluator.onUpdate = _onUpdate;
    PluginRef(evaluator) = _plugin;
    evaluator.plugOptions = _options;
    evaluator.startValue = _startValue;
    evaluator.endValue = _endValue;
    evaluator.changeValue = _changeValue;
    DOTweenInternals.Duration(evaluator) = duration;
    DOTweenInternals.Loops(evaluator) = loops;
    DOTweenInternals.LoopTypeRef(evaluator) = loopType;
    DOTweenInternals.EaseType(evaluator) = ease;
    DOTweenInternals.CustomEase(evaluator) = customEase;
    evaluator.easeOvershootOrAmplitude = _overshoot;
    evaluator.easePeriod = _period;
    return evaluator;
  }

  // The evaluator is shared by every record of this type; drop the references so it does not keep
  // a destroyed level's objects alive.
  private static void Unload()
  {
    TweenerCore<T1, T2, TPlugOptions> evaluator = _evaluator;
    evaluator.getter = null;
    evaluator.setter = null;
    evaluator.onUpdate = null;
  }

  private static TweenerCore<T1, T2, TPlugOptions> CreateEvaluator()
  {
    var evaluator =
      (TweenerCore<T1, T2, TPlugOptions>)
        Activator.CreateInstance(typeof(TweenerCore<T1, T2, TPlugOptions>), nonPublic: true);
    // Goto refuses inactive tweens and runs startup on fresh ones; this tween is never registered
    // with DOTween, so neither may happen.
    DOTweenInternals.SetActive(evaluator, true);
    DOTweenInternals.StartupDone(evaluator) = true;
    return evaluator;
  }

  // DOTween's shake and punch tweens change their waypoint arrays at startup.
  private static T CopyIfArray<T>(T value) => value is Array array ? (T)array.Clone() : value;
}
