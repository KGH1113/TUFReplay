using System.Collections.Generic;
using DG.Tweening;

namespace TUFReplay.Replay.Seeking.Timeline;

// Grabbing the handle pauses the game, but not DOTween in that frame: its deltaTime was taken
// before the pause, so DOTween's update at the end of the frame moves every running tween once
// more and writes over what the timeline had just shown. A tween running at the grab then kept its
// value through the whole drag (a filter stayed on, a decoration kept its size). The level's tweens
// are paused at the grab instead. A handoff kills them, paused or not; ADOFAI's ResetScene kills only
// playing ones, so a restart plays them again first.
internal static class LiveTweenFreeze
{
  private static readonly List<Tween> Found = new List<Tween>(256);
  private static readonly List<Tween> Paused = new List<Tween>(256);

  // Pauses the running tweens that follow the game's time; returns how many.
  internal static int Pause()
  {
    Release();
    if (!DOTweenInternals.Resolve())
      return 0;
    List<Tween> playing = DOTween.PlayingTweens(Found);
    if (playing != null)
    {
      for (int i = 0; i < playing.Count; i++)
      {
        Tween tween = playing[i];
        if (tween == null || !tween.active || DOTweenInternals.IsIndependentUpdate(tween))
          continue;
        tween.Pause();
        Paused.Add(tween);
      }
    }
    Found.Clear();
    return Paused.Count;
  }

  // Plays again the paused tweens still alive, so a restart's ResetScene kills them and its
  // checkpoint scrub does not find them paused where ADOFAI keeps them.
  internal static void Release()
  {
    for (int i = 0; i < Paused.Count; i++)
    {
      Tween tween = Paused[i];
      if (tween != null && tween.active && !tween.IsPlaying())
        tween.Play();
    }
    Paused.Clear();
  }

  // After a handoff killed them: DOTween may reuse the killed tweens for new ones.
  internal static void Forget() => Paused.Clear();
}
