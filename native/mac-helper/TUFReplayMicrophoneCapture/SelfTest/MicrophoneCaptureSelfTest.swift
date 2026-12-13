import Foundation
import CoreMedia

enum MicrophoneCaptureSelfTest {
  struct Result {
    let bytes: Int
  }

  static func run() throws -> Result {
    let frameCount: Int64 = 480
    var audio = try PcmWaveFile.header(frameCount: frameCount)
    audio.append(Data(repeating: 0, count: Int(frameCount) * 2))
    guard audio.count == PcmWaveFile.headerSize + 960 else {
      throw CaptureError.message("Synthetic WAV size validation failed.")
    }
    guard String(decoding: audio[0..<4], as: UTF8.self) == "RIFF" else {
      throw CaptureError.message("Synthetic WAV header validation failed.")
    }

    let command = try JSONDecoder().decode(
      CommandRequest.self,
      from: Data(#"{"command":"devices"}"#.utf8)
    )
    guard command.command == CommandName.devices.rawValue else {
      throw CaptureError.message("JSON command protocol validation failed.")
    }

    let authorizeCommand = try JSONDecoder().decode(
      CommandRequest.self,
      from: Data(#"{"command":"authorize"}"#.utf8)
    )
    guard authorizeCommand.command == CommandName.authorize.rawValue else {
      throw CaptureError.message("Authorization request command validation failed.")
    }

    let authorizationCommand = try JSONDecoder().decode(
      CommandRequest.self,
      from: Data(#"{"command":"authorizationStatus"}"#.utf8)
    )
    guard authorizationCommand.command == CommandName.authorizationStatus.rawValue else {
      throw CaptureError.message("Authorization status command validation failed.")
    }

    for status in MicrophoneAuthorizationStatus.allCases {
      let encoded = try JsonLineCodec.encode(AuthorizationResponse(authorizationStatus: status))
      guard
        let data = encoded.data(using: .utf8),
        let object = try JSONSerialization.jsonObject(with: data) as? [String: Any],
        object["ok"] as? Bool == true,
        object["authorizationStatus"] as? String == status.rawValue
      else {
        throw CaptureError.message("Authorization response encoding failed for \(status.rawValue).")
      }
    }

    try SocketTransportSelfTest.run()
    try verifyCaptureClock()
    try WebcamCaptureSelfTest.run()

    let path = FileManager.default.temporaryDirectory
      .appendingPathComponent("tufreplay-microphone-self-test.wav")
    try audio.write(to: path, options: .atomic)
    defer { try? FileManager.default.removeItem(at: path) }
    return Result(bytes: audio.count)
  }

  private static func verifyCaptureClock() throws {
    let hostNs: UInt64 = 9_007_199_254_740_993
    let response = CaptureEndResponse(frameCount: 480, deviceId: nil, firstSampleHostTimeNs: hostNs)
    let json = try JsonLineCodec.encode(response)
    struct TimestampResponse: Decodable { let firstSampleHostTimeNs: UInt64 }
    let decoded = try JSONDecoder().decode(TimestampResponse.self, from: Data(json.utf8))
    guard decoded.firstSampleHostTimeNs == hostNs else {
      throw CaptureError.message("First-sample host timestamp lost precision in the end response.")
    }
    guard let hostTime = HostClock.time(nanoseconds: hostNs), HostClock.nanoseconds(hostTime) == hostNs else {
      throw CaptureError.message("Host nanoseconds did not survive the CoreMedia round trip.")
    }

    let hostClock = CMClockGetHostTimeClock()
    // The game reads CLOCK_UPTIME_RAW for the same instant. This must hold
    // natively and under Rosetta, where mach_absolute_time units differ.
    let uptimeBefore = clock_gettime_nsec_np(CLOCK_UPTIME_RAW)
    let hostNow = HostClock.nanoseconds(CMClockGetTime(hostClock))
    let uptimeAfter = clock_gettime_nsec_np(CLOCK_UPTIME_RAW)
    guard let hostNow, hostNow + 1_000 >= uptimeBefore, hostNow <= uptimeAfter + 1_000 else {
      throw CaptureError.message("CoreMedia host time is not CLOCK_UPTIME_RAW nanoseconds.")
    }
    var timebase: CMTimebase?
    guard CMTimebaseCreateWithSourceClock(
      allocator: kCFAllocatorDefault, sourceClock: hostClock, timebaseOut: &timebase
    ) == noErr, let timebase else {
      throw CaptureError.message("Could not create the synthetic capture clock.")
    }
    let hostAnchor = CMClockGetTime(hostClock)
    // Different capture epochs and a delayed/trimmed first callback must map
    // to the same host timestamp. This also covers repeated capture sessions.
    for epoch in [7.0, 48.94, 90_000.0] {
      let captureAnchor = CMTime(seconds: epoch, preferredTimescale: 1_000_000)
      guard CMTimebaseSetRateAndAnchorTime(
        timebase, rate: 1, anchorTime: captureAnchor, immediateSourceTime: hostAnchor
      ) == noErr else {
        throw CaptureError.message("Could not set the synthetic capture epoch.")
      }
      guard let firstHost = CaptureBufferTiming.firstSampleHostTimeNs(
        presentationTime: captureAnchor, skippedFrames: 480, sampleRate: 48_000, clock: timebase
      ) else {
        throw CaptureError.message("Capture sample timestamp conversion failed.")
      }
      guard let actual = HostClock.time(nanoseconds: firstHost) else {
        throw CaptureError.message("Capture sample host nanoseconds were out of range.")
      }
      let expected = CMTimeAdd(hostAnchor, CMTime(value: 1, timescale: 100))
      guard abs(CMTimeGetSeconds(CMTimeSubtract(actual, expected))) < 0.000_001 else {
        throw CaptureError.message("Capture clock epoch or trimmed samples shifted the host timestamp.")
      }
    }
    guard CaptureBufferTiming.firstSampleHostTimeNs(
      presentationTime: .invalid, skippedFrames: 0, sampleRate: 48_000, clock: hostClock
    ) == nil else {
      throw CaptureError.message("An invalid sample timestamp was accepted.")
    }
    try verifyCaptureContinuity()
  }

  private static func verifyCaptureContinuity() throws {
    let expected = CMTime(value: 48_000, timescale: 48_000)
    func at(_ frames: Int64) -> CMTime { CMTime(value: 48_000 + frames, timescale: 48_000) }
    let contiguous = CaptureBufferTiming.continuity(
      presentationTime: at(100), expectedTime: expected, sampleRate: 48_000, sampleCount: 1024)
    guard contiguous.silenceFrames == 0, contiguous.skippedFrames == 0 else {
      throw CaptureError.message("Timestamp jitter inside the tolerance changed the WAV.")
    }
    let lost = CaptureBufferTiming.continuity(
      presentationTime: at(1024), expectedTime: expected, sampleRate: 48_000, sampleCount: 1024)
    guard lost.silenceFrames == 1024, lost.skippedFrames == 0 else {
      throw CaptureError.message("A lost capture buffer was not filled with silence.")
    }
    let overlap = CaptureBufferTiming.continuity(
      presentationTime: at(-512), expectedTime: expected, sampleRate: 48_000, sampleCount: 1024)
    guard overlap.silenceFrames == 0, overlap.skippedFrames == 512 else {
      throw CaptureError.message("Overlapping capture frames were written twice.")
    }
    let jump = CaptureBufferTiming.continuity(
      presentationTime: at(10_000_000), expectedTime: expected, sampleRate: 48_000, sampleCount: 1024)
    guard jump.silenceFrames == CaptureBufferTiming.maximumGapFrames else {
      throw CaptureError.message("A capture clock jump wrote unbounded silence.")
    }
  }
}
