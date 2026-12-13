using System.Collections.Generic;
using DG.Tweening;

namespace TUFReplay.Replay.Seeking.Timeline;

// A handoff's live copies (ReplayTimelineHandoff) sit where ADOFAI kept the originals, so the
// effect that ended an original early ends its copy the same way (TweenSlot). A copy that effect
// cannot find would play on over whatever replaced it. So a copy whose original was ended early in
// the bake is also ended at that song position here, completed or not as the original was.
internal static class ResumedTweenDeadlines
{
  private const double Margin = 1e-4;

  private readonly struct Deadline
  {
    internal readonly double At;
    internal readonly Tween Copy;
    internal readonly TweenRecord Record;

    internal Deadline(double at, Tween copy, TweenRecord record)
    {
      At = at;
      Copy = copy;
      Record = record;
    }
  }

  private static readonly List<Deadline> Pending = new List<Deadline>(64);
  private static readonly System.Comparison<Deadline> ByTime = (a, b) => a.At.CompareTo(b.At);
  private static int _next;

  // Forgets the last handoff's copies; the next handoff kills them with every other level tween.
  internal static void Reset()
  {
    Pending.Clear();
    _next = 0;
  }

  // Notes a copy whose original the bake ended before its natural end.
  internal static void Watch(Tween copy, TweenRecord record, double pitch)
  {
    if (copy == null || record == null || record.End >= record.NaturalEnd(pitch) - Margin)
      return;
    // DOTween can reuse a killed tween for a new one; the id tells this copy apart from that.
    copy.id = record;
    Pending.Add(new Deadline(record.End, copy, record));
  }

  // After the copies are noted.
  internal static void Arm()
  {
    Pending.Sort(ByTime);
    _next = 0;
  }

  // Every frame ADOFAI plays on.
  internal static void Tick(double songPosition)
  {
    while (_next < Pending.Count && Pending[_next].At <= songPosition)
    {
      Deadline deadline = Pending[_next++];
      Tween copy = deadline.Copy;
      // Ended already, by the effect that ended the original.
      if (!copy.active || !ReferenceEquals(copy.id, deadline.Record))
        continue;
      copy.Kill(deadline.Record.EndedComplete);
    }
  }
}
