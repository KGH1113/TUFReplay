using System.Collections.Generic;
using System.Runtime.InteropServices;
using TUFReplay.ModApi.Playback;
using TUFReplay.Replay.Models;
using TUFReplay.Shared.NativeInput;
using UnityEngine;

namespace TUFReplay.Replay.Playback;

/// <summary>
/// Hands a replay's recorded keys to mods through <see cref="ReplayApi"/>, at their recorded
/// times on the session clock. It runs beside the OS input the replay still sends, and does not
/// wait for the game window's focus: a key viewer shows every recorded key.
/// </summary>
internal sealed class ReplayKeyFeed
{
  // On Windows the recorded virtual-key codes are the codes SkyHook reports, so mods that bind
  // native codes can match them. macOS records virtual key codes, but SkyHook reports USB HID
  // usages on newer game versions, so a native code would name the wrong key there.
  private static readonly bool SendsNativeKeys = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

  private readonly long[] _timesUs;
  private readonly KeyCode[] _keys;
  private readonly int[] _nativeKeys;
  private readonly RecordInputFlags[] _flags;

  // The bool identifies holds restored on seek, invisible to edge-only providers.
  private readonly Dictionary<(KeyCode Key, int? Native), bool> _held = new();
  private readonly List<(KeyCode Key, int? Native)> _release = new();
  private Dictionary<(KeyCode Key, int? Native), KeyHistory> _history;
  private int _next;

  /// <param name="inputs">The run's inputs, normalized for playback on this machine.</param>
  public ReplayKeyFeed(IReadOnlyList<RecordedInput> inputs)
  {
    var times = new List<long>(inputs.Count);
    var keys = new List<KeyCode>(inputs.Count);
    var natives = new List<int>(inputs.Count);
    var flags = new List<RecordInputFlags>(inputs.Count);
    foreach (RecordedInput input in inputs)
    {
      NativeInputKeyCodeMapper.TryGetPlaybackKeyCode(input, out KeyCode key);
      // A key only a native code names still reaches mods that bind native codes.
      if (key == KeyCode.None && (!SendsNativeKeys || input.Key < 0))
        continue;
      times.Add(input.TimeUs);
      keys.Add(key);
      natives.Add(input.Key);
      flags.Add(input.Flags);
    }
    _timesUs = times.ToArray();
    _keys = keys.ToArray();
    _nativeKeys = natives.ToArray();
    _flags = flags.ToArray();
  }

  public int Count => _timesUs.Length;

  /// <summary>
  /// Sends every key recorded up to <paramref name="replayTimeUs"/>. A key that is late arrives
  /// with the session time it should have had, measured back from <paramref name="nowTicks"/>.
  /// </summary>
  public void AdvanceTo(long replayTimeUs, long nowTicks)
  {
    while (_next < _timesUs.Length && _timesUs[_next] <= replayTimeUs)
    {
      long lateTicks = (replayTimeUs - _timesUs[_next]) * 10;
      long ticks = nowTicks - lateTicks;
      Send(_next, ticks < 0 ? 0 : ticks);
      _next++;
    }
  }

  /// <summary>Moves to <paramref name="replayTimeUs"/> without sending the keys in between; held keys are released.</summary>
  public void SkipTo(long replayTimeUs, long nowTicks)
  {
    ReleaseAll(nowTicks);
    // Upper bound: all inputs exactly on the target belong to the restored state.
    int start = 0;
    int end = _timesUs.Length;
    while (start < end)
    {
      int mid = start + (end - start) / 2;
      if (_timesUs[mid] <= replayTimeUs)
        start = mid + 1;
      else
        end = mid;
    }
    _next = start;
  }

  private (KeyCode Key, int? Native) Code(int index) =>
    (_keys[index], SendsNativeKeys ? _nativeKeys[index] : (int?)null);

  /// <summary>After each provider has its start value, restore totals and held keys without replaying old edges.</summary>
  internal void RestoreKeys(long nowTicks)
  {
    if (!ReplaySessions.WantsKeyHistory)
      return;

    _history ??= IndexKeys();
    foreach (var pair in _history)
    {
      var (presses, held) = pair.Value.Before(_next);
      var (key, native) = pair.Key;
      ReplaySessions.KeyCount(key, native, presses, nowTicks);
      if (held)
      {
        _held[pair.Key] = true;
        ReplaySessions.KeyState(key, native, true, nowTicks, seek: true);
      }
    }
  }

  // No scan during ordinary playback. Index once, then binary search each key's
  // transitions when a scrub moves either way, including across equal timestamps.
  private Dictionary<(KeyCode, int?), KeyHistory> IndexKeys()
  {
    var result = new Dictionary<(KeyCode, int?), KeyHistory>();
    for (int i = 0; i < _keys.Length; i++)
    {
      var key = Code(i);
      if (!result.TryGetValue(key, out KeyHistory history))
        result.Add(key, history = new KeyHistory());
      history.Add(i, _flags[i]);
    }
    return result;
  }

  private sealed class KeyHistory
  {
    // Accepted transitions always alternate down/up. A synchronized down starts
    // a hold like any other, but does not add to a cumulative press counter.
    private readonly List<int> _changes = new();
    private List<int> _snapshots;

    internal void Add(int index, RecordInputFlags flags)
    {
      bool down = (flags & RecordInputFlags.Down) != 0;
      if (down == (_changes.Count % 2 != 0))
        return;
      _changes.Add(index);
      if (down && (flags & RecordInputFlags.HeldAtCapture) != 0)
        (_snapshots ??= new List<int>()).Add(index);
    }

    internal (int Presses, bool Held) Before(int next)
    {
      int changes = CountBefore(_changes, next);
      int snapshots = _snapshots == null ? 0 : CountBefore(_snapshots, next);
      return ((changes + 1) / 2 - snapshots, changes % 2 != 0);
    }

    private static int CountBefore(List<int> indices, int next)
    {
      int found = indices.BinarySearch(next);
      return found < 0 ? ~found : found;
    }
  }

  /// <summary>Releases every key the replay still holds.</summary>
  public void ReleaseAll(long nowTicks)
  {
    if (_held.Count == 0)
      return;
    _release.Clear();
    _release.AddRange(_held.Keys);
    foreach (var code in _release)
    {
      if (_held[code])
        ReplaySessions.KeyState(code.Key, code.Native, false, nowTicks, seek: true);
      else
        ReplaySessions.Key(code.Key, code.Native, false, nowTicks);
    }
    _held.Clear();
  }

  private void Send(int index, long ticks)
  {
    var code = Code(index);
    bool down = (_flags[index] & RecordInputFlags.Down) != 0;
    if (down)
      _held[code] = false;
    else
      _held.Remove(code);
    if (down && (_flags[index] & RecordInputFlags.HeldAtCapture) != 0)
      ReplaySessions.KeyState(code.Key, code.Native, true, ticks, seek: false);
    else
      ReplaySessions.Key(code.Key, code.Native, down, ticks);
  }
}
