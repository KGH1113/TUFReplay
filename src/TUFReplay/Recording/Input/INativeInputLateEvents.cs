namespace TUFReplay.Recording.Input;

// Sources that notice events reaching them late. macOS's event tap does: an event delivered more
// than a second after it happened marks the run input_event_delayed, and these tell which.
internal interface INativeInputLateEvents
{
  // The late events since the last take; false when there were none.
  bool TryTakeLateEvents(out NativeInputLateEvents late);
}

internal readonly struct NativeInputLateEvents
{
  internal NativeInputLateEvents(long count, NativeInputLateEvent first, NativeInputLateEvent slowest)
  {
    Count = count;
    First = first;
    Slowest = slowest;
  }

  internal readonly long Count;

  // Empty (DelayNs 0) when every late event came while the source was handing the last ones over.
  internal readonly NativeInputLateEvent First;
  internal readonly NativeInputLateEvent Slowest;
}

internal readonly struct NativeInputLateEvent
{
  internal NativeInputLateEvent(long captureTicks, long delayNs, string name)
  {
    CaptureTicks = captureTicks;
    DelayNs = delayNs;
    Name = name;
  }

  // When it happened, in Stopwatch ticks like NativeInputTransition.CaptureTimestampTicks.
  internal readonly long CaptureTicks;

  // How long after that the source received it.
  internal readonly long DelayNs;

  // The event as the source names it, such as "keyDown 0x31".
  internal readonly string Name;
}
