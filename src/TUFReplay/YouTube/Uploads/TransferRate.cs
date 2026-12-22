using System;
using System.Collections.Generic;

namespace TUFReplay.YouTube.Uploads;

/// <summary>How fast bytes left over the last seconds, steady enough to tell the remaining time from.</summary>
internal sealed class TransferRate
{
  private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
  private static readonly TimeSpan SampleEvery = TimeSpan.FromMilliseconds(500);
  private static readonly TimeSpan EnoughToTell = TimeSpan.FromSeconds(2);

  private readonly Queue<KeyValuePair<TimeSpan, long>> _samples = new Queue<KeyValuePair<TimeSpan, long>>();
  private KeyValuePair<TimeSpan, long> _newest;

  /// <summary>Null until enough time has passed to tell.</summary>
  public double? BytesPerSecond { get; private set; }

  public void Add(TimeSpan now, long totalBytes)
  {
    if (_samples.Count > 0 && now - _newest.Key < SampleEvery)
      return;
    _newest = new KeyValuePair<TimeSpan, long>(now, totalBytes);
    _samples.Enqueue(_newest);
    while (now - _samples.Peek().Key > Window)
      _samples.Dequeue();
    KeyValuePair<TimeSpan, long> oldest = _samples.Peek();
    double seconds = (now - oldest.Key).TotalSeconds;
    BytesPerSecond = seconds >= EnoughToTell.TotalSeconds ? Math.Max(0, (totalBytes - oldest.Value) / seconds) : null;
  }

  /// <summary>Forgets the past, since time spent waiting says nothing about the connection.</summary>
  public void Reset()
  {
    _samples.Clear();
    BytesPerSecond = null;
  }
}
