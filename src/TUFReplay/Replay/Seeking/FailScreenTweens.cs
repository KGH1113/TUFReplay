using System;
using System.Collections.Generic;
using DG.Tweening;
using HarmonyLib;
using TUFReplay.Replay.Seeking.Timeline;

namespace TUFReplay.Replay.Seeking;

// After the death ADOFAI starts no more effects (scrVfxPlus is turned off) and stops the song, so
// what still moves on the fail screen are the tweens that were running at the death, on game time,
// until they end. They are taken right before the death animation adds its own, and kept alive
// past their end while the replay is on the fail screen, so a timeline move can put them at any
// time after the death, back as well as forward.
internal static class FailScreenTweens
{
  private readonly struct Kept
  {
    internal readonly Tween Tween;
    internal readonly float Position;
    internal readonly float ElapsedDelay;
    internal readonly bool AutoKill;
    internal readonly bool Recyclable;

    internal Kept(Tween tween, float position, float elapsedDelay, bool autoKill, bool recyclable)
    {
      Tween = tween;
      Position = position;
      ElapsedDelay = elapsedDelay;
      AutoKill = autoKill;
      Recyclable = recyclable;
    }
  }

  private static readonly List<Kept> Tweens = new List<Kept>(256);
  private static readonly HashSet<Tween> KeptSet = new HashSet<Tween>();
  private static readonly List<Tween> Found = new List<Tween>(256);
  private static AccessTools.FieldRef<Tween, bool> _autoKill;
  private static AccessTools.FieldRef<Tween, bool> _isRecyclable;
  private static AccessTools.FieldRef<Tween, float> _elapsedDelay;
  private static bool _resolved;
  private static bool _available;

  internal static int Count => Tweens.Count;

  // At the death, before PlanetarySystem.Die starts the death animation's tweens.
  internal static void Capture()
  {
    Release();
    if (!Resolve())
      return;
    DOTween.PlayingTweens(Found);
    for (int i = 0; i < Found.Count; i++)
    {
      Tween tween = Found[i];
      if (tween == null || !tween.active || DOTweenInternals.IsIndependentUpdate(tween))
        continue;
      Tweens.Add(
        new Kept(tween, tween.Elapsed(includeLoops: true), _elapsedDelay(tween), _autoKill(tween), _isRecyclable(tween))
      );
      KeptSet.Add(tween);
      // A completed tween stays to be moved back, and a killed one is never reused for another.
      _autoKill(tween) = false;
      _isRecyclable(tween) = false;
    }
    Found.Clear();
  }

  // Puts the kept tweens where they are this long after the death. The other tweens (the death
  // animation's, effects the death started) can only go forward, by advanceOthers seconds.
  internal static void MoveTo(float secondsSinceDeath, float advanceOthers)
  {
    for (int i = 0; i < Tweens.Count; i++)
    {
      Kept kept = Tweens[i];
      Tween tween = kept.Tween;
      // ADOFAI may have killed one since, as an effect's callback does.
      if (tween == null || !tween.active)
        continue;
      float position = PositionAt(kept, secondsSinceDeath);
      if (position > tween.Elapsed(includeLoops: true))
        tween.GotoWithCallbacks(position, andPlay: true);
      else
        tween.Goto(position, andPlay: true);
    }
    if (advanceOthers > 0f)
      ReplayTweenAdvancer.Advance(advanceOthers, KeptSet);
  }

  // Leaving the fail screen: each kept tween is killed on completion again, and one already done
  // goes now (ResetScene kills only playing tweens).
  internal static void Release()
  {
    for (int i = 0; i < Tweens.Count; i++)
    {
      Kept kept = Tweens[i];
      Tween tween = kept.Tween;
      if (tween == null || !tween.active)
        continue;
      _autoKill(tween) = kept.AutoKill;
      _isRecyclable(tween) = kept.Recyclable;
      if (kept.AutoKill && tween.IsComplete())
        tween.Kill();
    }
    Tweens.Clear();
    KeptSet.Clear();
  }

  // The tween's own time this long after the death: its delay first, then its position, which a
  // tween with an end does not pass.
  private static float PositionAt(Kept kept, float seconds)
  {
    Tween tween = kept.Tween;
    float step = seconds * tween.timeScale * DOTween.timeScale;
    float delayLeft = tween.Delay() - kept.ElapsedDelay;
    float position = delayLeft > 0f ? Math.Max(0f, step - delayLeft) : kept.Position + step;
    if (tween.Loops() >= 0)
      position = Math.Min(position, tween.Duration(includeLoops: true));
    return position;
  }

  private static bool Resolve()
  {
    if (_resolved)
      return _available;
    _resolved = true;
    try
    {
      _autoKill = AccessTools.FieldRefAccess<Tween, bool>("autoKill");
      _isRecyclable = AccessTools.FieldRefAccess<Tween, bool>("isRecyclable");
      _elapsedDelay = AccessTools.FieldRefAccess<Tween, float>("elapsedDelay");
      _available = DOTweenInternals.Resolve();
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("FailScreenTweens", exception);
      _available = false;
    }
    return _available;
  }
}
