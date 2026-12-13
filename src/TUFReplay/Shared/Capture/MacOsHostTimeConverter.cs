using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TUFReplay.Shared.Capture;

// Maps between Stopwatch ticks and the capture helper's host times.
//
// The helper's host times are CLOCK_UPTIME_RAW nanoseconds, not
// mach_absolute_time units. ADOFAI can run under Rosetta while the helper,
// started through LaunchServices, runs natively, and the two processes then
// count mach time in different units (nanoseconds vs 24 MHz ticks).
// CLOCK_UPTIME_RAW nanoseconds are the same in both.
internal sealed class MacOsHostTimeConverter
{
  private const int ClockUptimeRaw = 8;
  private readonly ulong _hostOriginNs;
  private readonly long _stopwatchOrigin;

  // Sample the same host clock locally; IPC delivery time is irrelevant.
  internal static MacOsHostTimeConverter CaptureSystemClock()
  {
    long before = Stopwatch.GetTimestamp();
    ulong hostOriginNs = ClockGetTimeNsecNp(ClockUptimeRaw);
    long after = Stopwatch.GetTimestamp();
    if (hostOriginNs == 0)
      throw new InvalidOperationException("The macOS host clock could not be read.");
    return new MacOsHostTimeConverter(hostOriginNs, before + (after - before) / 2L);
  }

  internal MacOsHostTimeConverter(ulong hostOriginNs, long stopwatchOrigin)
  {
    _hostOriginNs = hostOriginNs;
    _stopwatchOrigin = stopwatchOrigin;
  }

  public long ToStopwatchTicks(ulong hostNanoseconds)
  {
    double deltaNs =
      hostNanoseconds >= _hostOriginNs ? hostNanoseconds - _hostOriginNs : -(double)(_hostOriginNs - hostNanoseconds);
    return _stopwatchOrigin + (long)Math.Round(deltaNs * Stopwatch.Frequency / 1_000_000_000d);
  }

  internal ulong ToHostNanoseconds(long stopwatchTicks)
  {
    if (stopwatchTicks <= 0)
      throw new ArgumentOutOfRangeException(nameof(stopwatchTicks));
    double deltaNs = (stopwatchTicks - _stopwatchOrigin) * 1_000_000_000d / Stopwatch.Frequency;
    return deltaNs >= 0
      ? checked(_hostOriginNs + (ulong)Math.Round(deltaNs))
      : checked(_hostOriginNs - (ulong)Math.Round(-deltaNs));
  }

  [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "clock_gettime_nsec_np")]
  private static extern ulong ClockGetTimeNsecNp(int clockId);
}
