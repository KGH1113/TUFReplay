using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace TUFReplay.Replay.Seeking.Timeline;

// The baked level as a list of changes, and a cursor that moves the scene to any song position.
// It never needs to know which property a record writes:
// - Forward: records that ended in between leave their final values, in the order they ended;
//   then every record running at the target writes its value there, oldest first, so the newest
//   writer wins as it does in DOTween's update order.
// - Backward: records that started in between restore the value they found, newest first; then
//   the running records write their values.
// Records on the same channels (TimelineChannels) write over each other, so a record whose every
// channel is written again further along the same move is skipped. That keeps long moves, and the
// resync at the start of a drag, to about one write per channel instead of one per record.
internal sealed class ReplayTimeline
{
  private readonly TimelineRecord[] _records;
  private readonly int[] _byStart;
  private readonly int[] _byEnd;

  // Per position in _byEnd: the next position at which all of this record's channels have been
  // written again by records that ended later (int.MaxValue when some never are). Going forward up
  // to a position past it, the record's end value is written over and can be skipped.
  private readonly int[] _endWrittenOverAt;

  // Per position in _byStart: the lowest of the positions of the last earlier-starting record on
  // each of this record's channels (-1 when one of its channels has none). Going back down to a
  // position at or below it, an older record restores those channels last, so this record's prior
  // can be skipped.
  private readonly int[] _startRestoredFrom;

  // Ends in _byStart order, for the scan for running records.
  private readonly double[] _endByStart;

  // Channels whose first record is an instant change, by that record's start: record and channel.
  // The values before them are the level's own (after its preparation), which ADOFAI's checkpoint
  // restart does not always put back (it leaves filters, bloom and floor styles as they were).
  private readonly int[] _baselineRecords;
  private readonly int[] _baselineChannels;

  // Running records sharing channels: only the newest writes. Stamped per move.
  private readonly int[] _channelStamp;
  private readonly List<int> _writers = new List<int>();
  private int _stamp;

  private readonly List<int> _active = new List<int>();
  private readonly double _pitch;
  private double _cursor;

  // Built off the main thread: reads the records' captured objects, never Unity's state.
  internal ReplayTimeline(List<TimelineRecord> records, double pitch)
  {
    records.Sort((left, right) => left.Seq.CompareTo(right.Seq));
    _records = records.ToArray();
    _pitch = pitch;

    var channels = new TimelineChannels();
    for (int i = 0; i < _records.Length; i++)
      _records[i].AssignChannels(channels);
    ChannelCount = channels.Count;

    _byStart = SortedIndices((left, right) => Compare(left.Start, left.Seq, right.Start, right.Seq));
    _byEnd = SortedIndices((left, right) => Compare(left.End, left.Seq, right.End, right.Seq));
    _endWrittenOverAt = WrittenOverAt(_byEnd);
    _startRestoredFrom = RestoredFrom(_byStart, out _baselineRecords, out _baselineChannels);
    _endByStart = new double[_byStart.Length];
    for (int i = 0; i < _byStart.Length; i++)
      _endByStart[i] = _records[_byStart[i]].End;
    _channelStamp = new int[ChannelCount];

    EndTime = 0d;
    for (int i = 0; i < _records.Length; i++)
      EndTime = Math.Max(EndTime, _records[i].End);
    _cursor = double.PositiveInfinity;
  }

  internal int RecordCount => _records.Length;
  internal int ChannelCount { get; }

  // Off, every crossed record writes, as before channels; for checking the skipping.
  internal bool SkipWrittenOver { get; set; } = true;

  // Models baked beside the records: the camera's follow movement, the screen scroll offset, and
  // where the planet landed on each floor (floors move while the level plays).
  internal CameraFollowTrack Camera;
  internal ScrollTrack Scroll;
  internal UnityEngine.Vector3[] LandingPositions;
  internal int ActiveCount => _active.Count;
  internal double EndTime { get; }
  internal double Cursor => _cursor;

  // Right after the bake the scene holds the final value of every record.
  internal void SetCursorToEnd()
  {
    _cursor = double.PositiveInfinity;
    _active.Clear();
  }

  // Puts back the value every channel had before its first record, until the scene is as it was
  // before the first record. Runs until the deadline (Stopwatch ticks); call again with the same
  // position until it returns true. Starts from the level's end, where the bake leaves the scene.
  internal bool RewindToStart(ref int position, long deadline)
  {
    if (position < 0)
      position = _byStart.Length;
    while (position > 0)
    {
      position--;
      if (!SkipWrittenOver || _startRestoredFrom[position] < 0)
        _records[_byStart[position]].ApplyPrior();
      if ((position & 255) == 0 && Stopwatch.GetTimestamp() >= deadline)
        break;
    }
    if (position > 0)
      return false;
    _active.Clear();
    _cursor = double.NegativeInfinity;
    return true;
  }

  internal float RewindProgress(int position) =>
    position < 0 || _byStart.Length == 0 ? 0f : 1f - (float)position / _byStart.Length;

  // Writes every recorded property's value at this song position, whatever the scene shows now.
  // ADOFAI's checkpoint restart does not leave the scene as continuous play would (it completes
  // tweens other events own, and hides every floor still to appear), so a drag starts from this.
  // Channels of instant changes still to come get the value they have before their first change,
  // newest first, then everything that happened by this position is written over them.
  // Without compact every record is written, as a check of the skipping.
  internal int ResyncTo(double songPosition, bool compact = true)
  {
    _cursor = double.NegativeInfinity;
    _active.Clear();
    for (int i = _baselineRecords.Length - 1; i >= 0; i--)
    {
      TimelineRecord record = _records[_baselineRecords[i]];
      if (record.Start <= songPosition)
        break;
      record.ApplyPriorOf(_baselineChannels[i]);
    }
    bool skip = SkipWrittenOver;
    SkipWrittenOver = skip && compact;
    try
    {
      return MoveTo(songPosition);
    }
    finally
    {
      SkipWrittenOver = skip;
    }
  }

  // The tween records running at the cursor, oldest first: what a handoff starts again as live tweens.
  internal void CollectRunningTweens(List<TweenRecord> into)
  {
    for (int i = 0; i < _active.Count; i++)
    {
      if (_records[_active[i]] is TweenRecord tween)
        into.Add(tween);
    }
  }

  // Trusts that the scene already shows this song position, as after ADOFAI played up to it.
  internal void SetCursor(double songPosition)
  {
    _cursor = songPosition;
    _active.Clear();
    for (int i = 0; i < _records.Length; i++)
    {
      TimelineRecord record = _records[i];
      if (record.Start <= songPosition && songPosition < record.End)
        _active.Add(i);
    }
  }

  // Returns how many records were written.
  internal int MoveTo(double songPosition)
  {
    if (double.IsNaN(songPosition))
      return 0;
    int written = 0;
    if (songPosition > _cursor)
      written += MoveForward(songPosition);
    else if (songPosition < _cursor)
      written += MoveBackward(songPosition);
    _cursor = songPosition;
    return written + WriteRunning(songPosition);
  }

  // Running records write oldest first; one that a newer running record writes over is skipped.
  private int WriteRunning(double songPosition)
  {
    if (!SkipWrittenOver)
    {
      for (int i = 0; i < _active.Count; i++)
        _records[_active[i]].ApplyAt(songPosition, _pitch);
      return _active.Count;
    }
    if (++_stamp == int.MaxValue)
    {
      Array.Clear(_channelStamp, 0, _channelStamp.Length);
      _stamp = 1;
    }
    _writers.Clear();
    for (int i = _active.Count - 1; i >= 0; i--)
    {
      TimelineRecord record = _records[_active[i]];
      bool needed = Claim(record.Channel);
      int[] more = record.MoreChannels;
      if (more != null)
      {
        for (int c = 0; c < more.Length; c++)
          needed |= Claim(more[c]);
      }
      if (needed)
        _writers.Add(_active[i]);
    }
    for (int i = _writers.Count - 1; i >= 0; i--)
      _records[_writers[i]].ApplyAt(songPosition, _pitch);
    return _writers.Count;
  }

  private bool Claim(int channel)
  {
    if (_channelStamp[channel] == _stamp)
      return false;
    _channelStamp[channel] = _stamp;
    return true;
  }

  private int MoveForward(double target)
  {
    int written = 0;
    int first = double.IsNegativeInfinity(_cursor) ? 0 : UpperBound(_byEnd, _cursor, end: true);
    int last = UpperBound(_byEnd, target, end: true);
    for (int i = first; i < last; i++)
    {
      if (SkipWrittenOver && _endWrittenOverAt[i] < last)
        continue;
      _records[_byEnd[i]].ApplyEnd();
      written++;
    }

    RemoveActive(target, ended: true);
    int added = 0;
    int from = double.IsNegativeInfinity(_cursor) ? 0 : UpperBound(_byStart, _cursor, end: false);
    int to = UpperBound(_byStart, target, end: false);
    for (int i = from; i < to; i++)
    {
      if (_endByStart[i] > target)
      {
        _active.Add(_byStart[i]);
        added++;
      }
    }
    if (added > 0)
      _active.Sort();
    return written;
  }

  private int MoveBackward(double target)
  {
    int written = 0;
    int from = UpperBound(_byStart, target, end: false);
    int to = UpperBound(_byStart, _cursor, end: false);
    for (int i = to - 1; i >= from; i--)
    {
      if (SkipWrittenOver && _startRestoredFrom[i] >= from)
        continue;
      _records[_byStart[i]].ApplyPrior();
      written++;
    }

    RemoveActive(target, ended: false);
    int added = 0;
    int first = UpperBound(_byEnd, target, end: true);
    int last = UpperBound(_byEnd, _cursor, end: true);
    for (int i = first; i < last; i++)
    {
      int index = _byEnd[i];
      TimelineRecord record = _records[index];
      if (record.Start <= target && !record.IsPoint)
      {
        _active.Add(index);
        added++;
      }
    }
    if (added > 0)
      _active.Sort();
    return written;
  }

  // Drops the records that ended by the target (forward) or start after it (backward), in place;
  // a predicate lambda would allocate on every frame of a drag.
  private void RemoveActive(double target, bool ended)
  {
    int kept = 0;
    for (int i = 0; i < _active.Count; i++)
    {
      int index = _active[i];
      TimelineRecord record = _records[index];
      bool remove = ended ? record.End <= target : record.Start > target;
      if (!remove)
        _active[kept++] = index;
    }
    if (kept < _active.Count)
      _active.RemoveRange(kept, _active.Count - kept);
  }

  private int[] WrittenOverAt(int[] order)
  {
    var next = new int[ChannelCount];
    for (int c = 0; c < next.Length; c++)
      next[c] = int.MaxValue;
    var result = new int[order.Length];
    for (int i = order.Length - 1; i >= 0; i--)
    {
      TimelineRecord record = _records[order[i]];
      int at = next[record.Channel];
      next[record.Channel] = i;
      int[] more = record.MoreChannels;
      if (more != null)
      {
        for (int c = 0; c < more.Length; c++)
        {
          at = Math.Max(at, next[more[c]]);
          next[more[c]] = i;
        }
      }
      result[i] = at;
    }
    return result;
  }

  private int[] RestoredFrom(int[] order, out int[] baselineRecords, out int[] baselineChannels)
  {
    var previous = new int[ChannelCount];
    for (int c = 0; c < previous.Length; c++)
      previous[c] = -1;
    var result = new int[order.Length];
    var records = new List<int>();
    var channels = new List<int>();
    for (int i = 0; i < order.Length; i++)
    {
      TimelineRecord record = _records[order[i]];
      bool instant = record is InstantRecord;
      int from = previous[record.Channel];
      if (instant && from < 0)
      {
        records.Add(order[i]);
        channels.Add(record.Channel);
      }
      previous[record.Channel] = i;
      int[] more = record.MoreChannels;
      if (more != null)
      {
        for (int c = 0; c < more.Length; c++)
        {
          int before = previous[more[c]];
          if (instant && before < 0)
          {
            records.Add(order[i]);
            channels.Add(more[c]);
          }
          from = Math.Min(from, before);
          previous[more[c]] = i;
        }
      }
      result[i] = from;
    }
    baselineRecords = records.ToArray();
    baselineChannels = channels.ToArray();
    return result;
  }

  // First position whose time is greater than the given one.
  private int UpperBound(int[] order, double time, bool end)
  {
    if (double.IsPositiveInfinity(time))
      return order.Length;
    int low = 0;
    int high = order.Length;
    while (low < high)
    {
      int middle = low + (high - low) / 2;
      TimelineRecord record = _records[order[middle]];
      if ((end ? record.End : record.Start) <= time)
        low = middle + 1;
      else
        high = middle;
    }
    return low;
  }

  private int[] SortedIndices(Comparison<TimelineRecord> comparison)
  {
    int[] order = new int[_records.Length];
    for (int i = 0; i < order.Length; i++)
      order[i] = i;
    Array.Sort(order, (left, right) => comparison(_records[left], _records[right]));
    return order;
  }

  private static int Compare(double leftTime, int leftSeq, double rightTime, int rightSeq)
  {
    int byTime = leftTime.CompareTo(rightTime);
    return byTime != 0 ? byTime : leftSeq.CompareTo(rightSeq);
  }
}
