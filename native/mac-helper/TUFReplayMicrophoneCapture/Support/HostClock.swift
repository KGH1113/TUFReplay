import CoreMedia

// Host times cross the game protocol as CLOCK_UPTIME_RAW nanoseconds.
// ADOFAI can run under Rosetta while this helper runs natively, and the two
// processes then count mach_absolute_time in different units (nanoseconds vs
// 24 MHz ticks). CoreMedia's host clock is the same nanoseconds in both.
enum HostClock {
  static let timescale: CMTimeScale = 1_000_000_000

  static func nanoseconds(_ hostTime: CMTime) -> UInt64? {
    guard hostTime.isNumeric else { return nil }
    let scaled = CMTimeConvertScale(hostTime, timescale: timescale, method: .roundHalfAwayFromZero)
    guard scaled.isNumeric, scaled.value > 0 else { return nil }
    return UInt64(scaled.value)
  }

  static func time(nanoseconds: UInt64) -> CMTime? {
    guard nanoseconds > 0, nanoseconds <= UInt64(Int64.max) else { return nil }
    return CMTime(value: Int64(nanoseconds), timescale: timescale)
  }
}
