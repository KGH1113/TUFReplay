using System;

namespace TUFReplay.Replay.Seeking.Timeline;

// One recorded change to the scene. Start and End are song positions (songposition_minusi, chart
// seconds). A record drives its property from Start until End and then leaves its final value in
// place. Records with End == Start are points: they only have a value before and a value after.
internal abstract class TimelineRecord
{
  internal int Seq;
  internal double Start;
  internal double End;

  // What the record writes, as TimelineChannels tells it; records on the same channels write over
  // each other. Most records write one channel; MoreChannels holds the rest.
  internal int Channel;
  internal int[] MoreChannels;

  internal bool IsPoint => End <= Start;

  // Writes the value at a song position inside [Start, End).
  internal abstract void ApplyAt(double songPosition, double pitch);

  // Writes the value the record left behind at End.
  internal abstract void ApplyEnd();

  // Writes the value the property had right before Start.
  internal abstract void ApplyPrior();

  // Writes the value one of its channels had right before Start; records writing one thing write
  // their whole prior.
  internal virtual void ApplyPriorOf(int channel) => ApplyPrior();

  internal abstract void AssignChannels(TimelineChannels channels);
}

// A change that happens at once, outside DOTween: a text, a track style, a set of color fields.
internal sealed class InstantRecord : TimelineRecord
{
  private readonly Action _prior;
  private readonly Action _next;
  private readonly Delegate _writer;
  private readonly object[] _targets;
  private readonly Action<int> _priorOfTarget;

  // writer is the code that applies the change, and targets the objects it applies it to; without
  // a writer the record shares its channel with nothing. priorOfTarget restores one target alone.
  internal InstantRecord(
    Action prior,
    Action next,
    Delegate writer = null,
    object[] targets = null,
    Action<int> priorOfTarget = null
  )
  {
    _prior = prior;
    _next = next;
    _writer = writer;
    _targets = targets;
    _priorOfTarget = priorOfTarget;
  }

  internal override void ApplyAt(double songPosition, double pitch) => _next();

  internal override void ApplyEnd() => _next();

  internal override void ApplyPrior() => _prior();

  internal override void ApplyPriorOf(int channel)
  {
    if (_priorOfTarget == null || MoreChannels == null)
    {
      _prior();
      return;
    }
    if (channel == Channel)
    {
      _priorOfTarget(0);
      return;
    }
    for (int i = 0; i < MoreChannels.Length; i++)
    {
      if (MoreChannels[i] == channel)
      {
        _priorOfTarget(i + 1);
        return;
      }
    }
  }

  internal override void AssignChannels(TimelineChannels channels)
  {
    if (_writer == null)
    {
      Channel = channels.Unique();
      return;
    }
    if (_targets == null || _targets.Length == 0)
    {
      Channel = channels.ForTarget(_writer, null);
      return;
    }
    Channel = channels.ForTarget(_writer, _targets[0]);
    if (_targets.Length == 1)
      return;
    MoreChannels = new int[_targets.Length - 1];
    for (int i = 1; i < _targets.Length; i++)
      MoreChannels[i - 1] = channels.ForTarget(_writer, _targets[i]);
  }
}
