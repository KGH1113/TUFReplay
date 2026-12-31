using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TUFReplay.Shared.Capture;

// Maps between Stopwatch ticks and the capture helper's host times.
//
// Windows uses QPC and Linux CLOCK_MONOTONIC, both scaled to nanoseconds.
// On macOS the helper reports CLOCK_UPTIME_RAW nanoseconds, not
// mach_absolute_time units. ADOFAI can run under Rosetta while the helper,
// started through LaunchServices, runs natively, and the two processes then
// count mach time in different units (nanoseconds vs 24 MHz ticks).
// CLOCK_UPTIME_RAW nanoseconds are the same in both.
internal sealed class CaptureHostClock
{
  private const int ClockUptimeRaw = 8;
  private readonly ulong _hostOriginNs;
  private readonly long _stopwatchOrigin;

  // Sample the same host clock locally; IPC delivery time is irrelevant.
  internal static CaptureHostClock CaptureSystemClock()
  {
    long before = Stopwatch.GetTimestamp();
    ulong hostOriginNs = ReadHostTime();
    long after = Stopwatch.GetTimestamp();
    if (hostOriginNs == 0)
      throw new InvalidOperationException("The capture host clock could not be read.");
    return new CaptureHostClock(hostOriginNs, before + (after - before) / 2L);
  }

  internal CaptureHostClock(ulong hostOriginNs, long stopwatchOrigin)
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

  private static ulong ReadHostTime()
  {
    if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
      return ClockGetTimeNsecNp(ClockUptimeRaw);
    if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
    {
      if (!QueryPerformanceFrequency(out long frequency) || !QueryPerformanceCounter(out long count))
        return 0;
      return (ulong)(count / frequency) * 1_000_000_000UL
        + (ulong)((count % frequency) * 1_000_000_000d / frequency);
    }
    return ClockGetTime(1, out Timespec time) == 0 ? time.Seconds * 1_000_000_000UL + time.Nanoseconds : 0;
  }

  [StructLayout(LayoutKind.Sequential)]
  private struct Timespec
  {
    public ulong Seconds;
    public ulong Nanoseconds;
  }

  [DllImport("kernel32.dll")]
  private static extern bool QueryPerformanceFrequency(out long frequency);
  [DllImport("kernel32.dll")]
  private static extern bool QueryPerformanceCounter(out long count);
  [DllImport("libc", EntryPoint = "clock_gettime")]
  private static extern int ClockGetTime(int clockId, out Timespec result);

  [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "clock_gettime_nsec_np")]
  private static extern ulong ClockGetTimeNsecNp(int clockId);
}
