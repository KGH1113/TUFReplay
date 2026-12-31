using System.Reflection;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json.Linq;
using TUFReplay;
using TUFReplay.Activity.Charts;
using TUFReplay.Activity.Migrations;
using TUFReplay.Activity.Models;
using TUFReplay.Activity.Queries;
using TUFReplay.Activity.Repositories;
using TUFReplay.Activity.Tracking;
using TUFReplay.Calibration.Analysis;
using TUFReplay.Calibration.Levels;
using TUFReplay.Calibration.Models;
using TUFReplay.Calibration.Playback;
using TUFReplay.Calibration.Sessions;
using TUFReplay.Microphone.Capture;
using TUFReplay.Microphone.Devices;
using TUFReplay.Microphone.Models;
using TUFReplay.Microphone.Playback;
using TUFReplay.Microphone.Processing;
using TUFReplay.Microphone.Recording;
using TUFReplay.Microphone.Repositories;
using TUFReplay.Microphone.Timing;
using TUFReplay.Recording.Input;
using TUFReplay.Recording.Models;
using TUFReplay.Recording.Sessions;
using TUFReplay.Replay.Levels;
using TUFReplay.Replay.Models;
using TUFReplay.Replay.NativeInput;
using TUFReplay.Replay.Patches;
using TUFReplay.Replay.Playback;
using TUFReplay.Replay.Preparation;
using TUFReplay.Replay.Sessions;
using TUFReplay.Replay.Timeline;
using TUFReplay.Replay.Transport;
using TUFReplay.Shared.Database;
using TUFReplay.Shared.NativeInput;
using TUFReplay.Shared.Settings;
using TUFReplay.Shared.Timing;
using TUFReplay.Shared.Unity;
using TUFReplay.Webcam.Models;
using TUFReplay.Webcam.Timing;
using static TestFixture;

internal static class MicrophoneCalibrationSuite
{
  internal static void RunAll(string root)
  {
    TestMicrophoneCaptureChunking();
    TestPendingMicrophoneDisposition();
    TestHitMarginSnapshotReuse();
    TestWavWriter(root);
    TestPlaybackWaveReader(root);
    TestPcm16PrefetchBuffer();
    TestPcm16PrefetchUnderrunRecovery();
    TestMicrophonePlaybackDecisions();
    TestReplayMicrophoneRenderer();
    TestReplayMicrophoneChunkQueue();
    TestMicrophoneTimelineAnchor();
    TestReplayMicrophoneClock();
    TestMicrophoneTimelineTrack(root);
    TestCalibrationSettings(root);
    TestMicrophoneVolume(root);
    TestMicrophoneCalibrationState();
    TestCalibrationWaveforms(root);
  }

  private static void TestMicrophoneCaptureChunking()
  {
    int chunkFrames = UnityMicrophoneCaptureBackend.CaptureChunkFrames;
    int clipFrames = 48000 * 10;

    Assert(chunkFrames == 960, "Microphone capture chunks must stay within the 20 ms read budget.");
    Assert(
      UnityMicrophoneCaptureBackend.WriterQueueCapacity > clipFrames / chunkFrames,
      "Microphone writer queue cannot absorb a full loop-buffer backlog."
    );
    Assert(
      MicrophoneCaptureChunking.AvailableFrames(clipFrames - 1000, 1000, clipFrames) == 2000,
      "Microphone capture wraparound distance is incorrect."
    );
    Assert(
      MicrophoneCaptureChunking.NextChunkFrames(chunkFrames * 8, chunkFrames, false) == chunkFrames,
      "A capture hitch expanded the reusable read chunk."
    );
    Assert(
      MicrophoneCaptureChunking.NextChunkFrames(800, chunkFrames, false) == 0,
      "A partial live chunk was read before it was full."
    );
    Assert(
      MicrophoneCaptureChunking.NextChunkFrames(800, chunkFrames, true) == 800,
      "The final microphone tail was not drained."
    );
    Assert(
      MicrophoneCaptureChunking.AdvanceCursor(clipFrames - 1000, 2000, clipFrames) == 1000,
      "Microphone capture cursor did not wrap correctly."
    );
  }

  private static void TestPendingMicrophoneDisposition()
  {
    var recording = new CapturedMicrophoneRecording { RunId = "run" };
    int completed = 0;
    CapturedMicrophoneRecording observed = null;
    bool persisted = false;
    var disposition = new PendingMicrophoneDisposition(
      (value, shouldPersist) =>
      {
        completed++;
        observed = value;
        persisted = shouldPersist;
      }
    );

    disposition.CompleteDisposition(persist: true);
    Assert(completed == 0, "Microphone disposition ran before capture finalization.");
    disposition.CompleteCapture(recording);
    Assert(completed == 1, "Microphone disposition did not run after both gates completed.");
    Assert(ReferenceEquals(observed, recording) && persisted, "Microphone persistence decision was lost.");
    disposition.CompleteDisposition(persist: false);
    disposition.CompleteCapture(recording);
    Assert(completed == 1, "Microphone disposition completed more than once.");

    completed = 0;
    var captureFirst = new PendingMicrophoneDisposition(
      (_, shouldPersist) =>
      {
        completed++;
        persisted = shouldPersist;
      }
    );
    captureFirst.CompleteCapture(recording);
    Assert(completed == 0, "Finalized microphone capture ignored the editor-return gate.");
    captureFirst.CompleteDisposition(persist: false);
    Assert(completed == 1 && !persisted, "Deferred microphone discard decision was lost.");
  }

  private static void TestHitMarginSnapshotReuse()
  {
    var snapshot = new HitMarginSnapshot();
    int[] firstMargins = { 1, 2, 3 };

    Assert(!snapshot.Matches(firstMargins), "An empty hit margin snapshot matched values.");
    snapshot.Capture(firstMargins);
    int[] initialBuffer = snapshot.BufferForTesting;

    Assert(snapshot.Matches(new[] { 1, 2, 3 }), "Captured hit margins did not match.");
    Assert(!snapshot.Matches(new[] { 1, 2, 4 }), "Different hit margins matched the snapshot.");

    snapshot.Capture(new[] { 4, 5, 6 });
    Assert(
      ReferenceEquals(initialBuffer, snapshot.BufferForTesting),
      "Capturing same-length hit margins allocated a new buffer."
    );
    Assert(snapshot.Matches(new[] { 4, 5, 6 }), "Reused hit margin buffer was not updated.");
    Assert(
      snapshot.TryGetSingleIncrement(new[] { 4, 6, 6 }, out int incrementedMargin) && incrementedMargin == 1,
      "A single resolved hit margin increment was not detected."
    );
    Assert(
      !snapshot.TryGetSingleIncrement(new[] { 5, 6, 6 }, out _),
      "Multiple hit margin increments were accepted as one judgment."
    );

    snapshot.Reset();
    Assert(!snapshot.Matches(new[] { 4, 5, 6 }), "Reset hit margin snapshot remained valid.");
    snapshot.Capture(new[] { 7, 8, 9 });
    Assert(
      ReferenceEquals(initialBuffer, snapshot.BufferForTesting),
      "Reset discarded the reusable hit margin buffer."
    );

    snapshot.Capture(new[] { 1, 2 });
    Assert(
      !ReferenceEquals(initialBuffer, snapshot.BufferForTesting),
      "A changed hit margin count did not resize the snapshot buffer."
    );
  }

  private static void TestWavWriter(string root)
  {
    string path = Path.Combine(root, "writer.wav");
    using (var writer = new Pcm16WavWriter(path, 2))
    {
      float[] stereo = { 2f, -2f, 2f, 2f, -2f, -2f, 0.5f, 0.5f };
      Assert(writer.TryEnqueue(stereo, stereo.Length, 2), "WAV chunk was not queued.");
      Assert(writer.Complete() == 4, "WAV frame count is incorrect.");
    }

    byte[] wav = File.ReadAllBytes(path);
    Assert(System.Text.Encoding.ASCII.GetString(wav, 0, 4) == "RIFF", "RIFF header is missing.");
    Assert(System.Text.Encoding.ASCII.GetString(wav, 8, 4) == "WAVE", "WAVE header is missing.");
    Assert(BitConverter.ToInt32(wav, 40) == 8, "PCM byte length is incorrect.");
    Assert(BitConverter.ToInt16(wav, 44) == 0, "Stereo downmix is incorrect.");
    Assert(BitConverter.ToInt16(wav, 46) == short.MaxValue, "Positive clipping is incorrect.");
    Assert(BitConverter.ToInt16(wav, 48) == short.MinValue, "Negative clipping is incorrect.");
  }

  private static void TestPlaybackWaveReader(string root)
  {
    string sourcePath = Path.Combine(root, "playback-source.wav");
    using (var writer = new Pcm16WavWriter(sourcePath))
    {
      Assert(writer.TryEnqueue(new[] { 0f, 0.25f, -0.25f, 1f }, 4, 1), "Playback WAV was not queued.");
      Assert(writer.Complete() == 4, "Playback WAV frame count is incorrect.");
    }

    StoredMicrophoneRecording source = PlaybackRecording(sourcePath, 4);
    Pcm16WaveInfo info = Pcm16WaveFile.ReadAndValidate(source);
    Assert(info.DataOffset == 44 && info.DataLength == 8, "Playback WAV data location is incorrect.");

    byte[] original = File.ReadAllBytes(sourcePath);
    byte[] withUnknownChunk = new byte[original.Length + 10];
    Array.Copy(original, 0, withUnknownChunk, 0, 12);
    System.Text.Encoding.ASCII.GetBytes("JUNK").CopyTo(withUnknownChunk, 12);
    BitConverter.GetBytes(1).CopyTo(withUnknownChunk, 16);
    withUnknownChunk[20] = 0x7f;
    Array.Copy(original, 12, withUnknownChunk, 22, original.Length - 12);
    BitConverter.GetBytes(withUnknownChunk.Length - 8).CopyTo(withUnknownChunk, 4);
    string unknownChunkPath = Path.Combine(root, "playback-unknown-chunk.wav");
    File.WriteAllBytes(unknownChunkPath, withUnknownChunk);
    info = Pcm16WaveFile.ReadAndValidate(PlaybackRecording(unknownChunkPath, 4));
    Assert(info.DataLength == 8, "Playback WAV reader did not skip an unknown chunk.");

    StoredMicrophoneRecording mismatch = PlaybackRecording(sourcePath, 4);
    mismatch.SampleRate = 44100;
    AssertThrows<InvalidDataException>(
      () => Pcm16WaveFile.ReadAndValidate(mismatch),
      "Playback WAV metadata mismatch was accepted."
    );

    string truncatedPath = Path.Combine(root, "playback-truncated.wav");
    File.WriteAllBytes(truncatedPath, new byte[8]);
    AssertThrows<InvalidDataException>(
      () => Pcm16WaveFile.ReadAndValidate(PlaybackRecording(truncatedPath, 0)),
      "Truncated playback WAV was accepted."
    );

    byte[] floatFormat = (byte[])original.Clone();
    floatFormat[20] = 3;
    string floatPath = Path.Combine(root, "playback-float.wav");
    File.WriteAllBytes(floatPath, floatFormat);
    AssertThrows<InvalidDataException>(
      () => Pcm16WaveFile.ReadAndValidate(PlaybackRecording(floatPath, 4)),
      "Non-PCM16 playback WAV was accepted."
    );
  }

  private static void TestPcm16PrefetchBuffer()
  {
    byte[] source = new byte[24];
    for (int i = 0; i < source.Length; i++)
      source[i] = (byte)i;

    int callbackThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
    using var stream = new ThreadTrackingMemoryStream(source);
    using var prefetch = new Pcm16PrefetchBuffer(stream, 4, 16, 8);

    byte[] first = new byte[6];
    Assert(ReadPrefetched(prefetch, first, 6) == 6, "PCM prefetch did not fill the initial read.");
    Assert(first[0] == 4 && first[5] == 9, "PCM prefetch did not honor the WAV data offset or preserve byte order.");

    prefetch.Seek(8);
    byte[] sought = new byte[6];
    Assert(ReadPrefetched(prefetch, sought, 6) == 6, "PCM prefetch did not refill after seek.");
    Assert(sought[0] == 12 && sought[5] == 17, "PCM prefetch seek returned stale buffered data.");

    prefetch.Seek(14);
    byte[] tail = new byte[4];
    Assert(ReadPrefetched(prefetch, tail, 2, 4) == 2, "PCM prefetch did not stop at the data boundary.");
    Assert(tail[0] == 18 && tail[1] == 19, "PCM prefetch returned the wrong tail bytes.");
    Assert(stream.ReadThreadId != callbackThreadId, "PCM bytes were read on the consumer thread.");
    Assert(prefetch.Failure == null, "PCM prefetch worker failed during normal reads.");
  }

  private static void TestPcm16PrefetchUnderrunRecovery()
  {
    byte[] source = new byte[64];
    for (int i = 0; i < source.Length; i++)
      source[i] = (byte)i;

    using var stream = new ControlledReadStream(source, 8);
    using var prefetch = new Pcm16PrefetchBuffer(stream, 0, source.Length, 16);
    int initialGeneration = prefetch.Generation;
    Assert(WaitUntilReady(prefetch, initialGeneration, 8), "Delayed PCM prefetch never produced its first buffer.");

    byte[] first = new byte[8];
    Assert(prefetch.Read(first, 0, first.Length, 2) == 8, "Initial delayed PCM data was not consumed.");
    byte[] silence = new byte[8];
    Assert(prefetch.Read(silence, 0, silence.Length, 2) == 0, "An underrun blocked the consumer thread.");
    Assert(prefetch.Read(silence, 0, silence.Length, 2) == 0, "A consecutive underrun blocked the consumer thread.");
    Assert(
      prefetch.Generation == initialGeneration,
      "Repeated short reads created recovery seeks on the consumer thread."
    );

    int recoveryGeneration = prefetch.Seek(24);
    Assert(recoveryGeneration == initialGeneration + 1, "Underrun recovery was not coalesced into one generation.");
    stream.AllowBlockedReads();
    Assert(WaitUntilReady(prefetch, recoveryGeneration, 8), "PCM prefetch did not recover after the delayed read.");
    byte[] recovered = new byte[8];
    Assert(prefetch.Read(recovered, 0, recovered.Length, 2) == 8, "Recovered PCM data was unavailable.");
    Assert(
      recovered[0] == 24 && recovered[7] == 31,
      "A stale prefetch generation was played instead of the canonical recovery target."
    );
  }

  private static bool WaitUntilReady(Pcm16PrefetchBuffer prefetch, int generation, int minimumBytes)
  {
    for (int attempt = 0; attempt < 200; attempt++)
    {
      if (prefetch.IsReady(generation, minimumBytes))
        return true;
      System.Threading.Thread.Sleep(1);
    }
    return false;
  }

  private static void TestMicrophonePlaybackDecisions()
  {
    Assert(
      !ReplayMicrophonePlaybackDecisions.ShouldPlay(paused: false, microphoneAudible: false),
      "Replay microphone audio played against the unstable pre-roll timeline."
    );
    Assert(
      ReplayMicrophonePlaybackDecisions.ShouldPlay(paused: false, microphoneAudible: true),
      "Replay microphone audio did not play against the PlayerControl timeline."
    );
    Assert(
      !ReplayMicrophonePlaybackDecisions.ShouldPlay(paused: true, microphoneAudible: true),
      "Replay microphone audio kept playing while the replay was paused."
    );
  }

  private static int ReadPrefetched(Pcm16PrefetchBuffer prefetch, byte[] destination, int expected, int count = -1)
  {
    int requested = count < 0 ? destination.Length : count;
    int total = 0;
    for (int attempt = 0; attempt < 100 && total < expected; attempt++)
    {
      int read = prefetch.Read(destination, total, requested - total, 2);
      total += read;
      if (read == 0)
        System.Threading.Thread.Sleep(1);
    }

    return total;
  }

  private static long Ticks(double seconds) => (long)Math.Round(seconds * System.Diagnostics.Stopwatch.Frequency);

  private static void TestMicrophoneTimelineAnchor()
  {
    foreach (double rate in new[] { 0.75d, 1d, 1.5d, 2d })
    foreach (double frozenWait in new[] { 0d, 0.1d, 3.2d, 30d })
    foreach (double firstSampleDelay in new[] { -0.04d, 0d, 0.015d, 0.15d })
    foreach (double updateDelay in new[] { 0.001d, 0.017d, 0.25d })
    {
      const double begin = 20d;
      double firstSample = begin + firstSampleDelay;
      double resumed = begin + frozenWait;
      // The same conductor observation is used by native input and the mic.
      var timeline = new MicrophoneCaptureTimeline();
      timeline.Observe(Ticks(resumed + updateDelay), (long)Math.Round(updateDelay * rate * 1_000_000d), rate);
      MicrophoneTimeline map = timeline.Build(Ticks(firstSample), frozenStart: false);
      long offsetUs = MicrophoneCaptureTimeline.ToCaptureStartOffsetUs(map);
      long expectedOffsetUs = (long)Math.Round((firstSample - resumed) * 1_000_000d);
      Assert(Math.Abs(offsetUs - expectedOffsetUs) <= 2, "Capture origin changed with frozen wait or frame delay.");

      // Playback reaches the same musical position after an unrelated normal
      // countdown. A click one real second after release must select its WAV frame.
      long replayTimeUs = (long)Math.Round(rate * 1_000_000d);
      long actualFrame = ReplayMicrophoneClock.ToFrame(replayTimeUs, rate, offsetUs, 48000, 10_000_000);
      long mappedFrame = MicrophonePlaybackClock.ToFrame(
        MicrophoneTimelineMap.ToAudioTimeUs(map, replayTimeUs),
        48000,
        10_000_000
      );
      long expectedFrame = (long)Math.Round((resumed + 1d - firstSample) * 48000d);
      Assert(Math.Abs(actualFrame - expectedFrame) <= 1, "Normal replay countdown shifted a frozen-start click.");
      Assert(Math.Abs(mappedFrame - expectedFrame) <= 1, "The timeline map shifted a frozen-start click.");
    }

    var negative = new MicrophoneCaptureTimeline();
    negative.Observe(Ticks(10d), -500_000L, 2d);
    Assert(
      MicrophoneCaptureTimeline.ToCaptureStartOffsetUs(negative.Build(Ticks(9d), false)) == -1_250_000L,
      "Negative timeline anchor was clamped."
    );
    Assert(
      MicrophoneCaptureTimeline.ToCaptureStartOffsetUs(negative.Build(Ticks(10.5d), false)) == 250_000L,
      "Late capture start lost its sign."
    );

    TestMicrophoneTimelineJitter();
    TestMicrophoneTimelineSections();
    TestCaptureBoundary();
    TestMicrophoneTimelineCursor();
  }

  // ADOFAI's song position lags real time by a random part of one DSP buffer.
  // Every run must land on the same mean instead of one frame's random lag.
  private static void TestMicrophoneTimelineJitter()
  {
    const double bufferSeconds = 1024d / 48000d;
    var offsets = new List<long>();
    foreach (double phase in new[] { 0d, 0.3d, 0.61d, 0.97d })
    foreach (double framesPerSecond in new[] { 60d, 144d })
    {
      var timeline = new MicrophoneCaptureTimeline();
      for (int frame = 0; frame < framesPerSecond * 5d; frame++)
      {
        // The song position only advances when the DSP clock finishes a buffer.
        double realSeconds = 30d + frame / framesPerSecond;
        double dspSeconds =
          Math.Floor((realSeconds - 30d) / bufferSeconds - phase) * bufferSeconds + phase * bufferSeconds;
        long timelineUs = (long)Math.Round(dspSeconds * 1_000_000d);
        timeline.Observe(Ticks(realSeconds), timelineUs, 1d);
      }
      offsets.Add(MicrophoneCaptureTimeline.ToCaptureStartOffsetUs(timeline.Build(Ticks(29d), false)));
    }
    long spread = offsets.Max() - offsets.Min();
    Assert(spread <= 2_000L, "Microphone alignment still depends on one conductor update's DSP lag.");
    double expectedUs = -1_000_000d - bufferSeconds / 2d * 1_000_000d;
    Assert(
      offsets.All(offset => Math.Abs(offset - expectedUs) <= 2_000d),
      "Microphone alignment did not average the DSP buffer lag."
    );
  }

  private static void TestMicrophoneTimelineSections()
  {
    // Gameplay runs 0-3 s, pauses for 5 s, resumes, then clears at 6 s.
    var timeline = new MicrophoneCaptureTimeline();
    for (int frame = 0; frame <= 180; frame++)
      timeline.Observe(Ticks(100d + frame / 60d), frame * 1_000_000L / 60L, 1d);
    for (int frame = 0; frame <= 180; frame++)
      timeline.Observe(Ticks(108d + frame / 60d), 3_000_000L + frame * 1_000_000L / 60L, 1d);
    timeline.ObserveGameplayEnd(6_000_000L);
    timeline.Observe(Ticks(112d), 7_000_000L, 1d);
    MicrophoneTimeline map = timeline.Build(Ticks(99d), frozenStart: false);

    Assert(map.Points.Count(point => point.StartsSection) == 3, "Pause and clear sections were not recorded.");
    Assert(map.AudibleFromUs == null, "A normal countdown recording was muted before gameplay.");
    Assert(
      Math.Abs(MicrophoneTimelineMap.ToAudioTimeUs(map, 1_000_000L) - 2_000_000d) <= 2d,
      "Gameplay before the pause lost its microphone time."
    );
    Assert(
      Math.Abs(MicrophoneTimelineMap.ToAudioTimeUs(map, 4_000_000L) - 10_000_000d) <= 2d,
      "Audio recorded during the pause was played after it."
    );
    Assert(
      Math.Abs(MicrophoneTimelineMap.ToAudioTimeUs(map, 6_500_000L) - 12_500_000d) <= 2d,
      "The clear tail was not continuous with gameplay."
    );
    Assert(
      Math.Abs(MicrophoneTimelineMap.ToAudioTimeUs(map, -500_000L) - 500_000d) <= 2d,
      "Countdown audio before the first anchor was not extrapolated."
    );

    var pitched = new MicrophoneCaptureTimeline();
    for (int frame = 0; frame <= 120; frame++)
      pitched.Observe(Ticks(50d + frame / 60d), frame * 1_500_000L / 60L, 1.5d);
    pitched.ObserveGameplayEnd(3_000_000L);
    MicrophoneTimeline pitchedMap = pitched.Build(Ticks(50d), frozenStart: true);
    Assert(
      Math.Abs(MicrophoneTimelineMap.ToAudioTimeUs(pitchedMap, 3_000_000L) - 2_000_000d) <= 2d,
      "A pitched clear position used the wrong real time."
    );
    Assert(
      Math.Abs(MicrophoneTimelineMap.ToAudioTimeUs(pitchedMap, 3_500_000L) - 2_500_000d) <= 2d,
      "A pitched clear tail did not follow real time."
    );
    Assert(pitchedMap.AudibleFromUs == 0L, "The frozen-start pre-roll was not clamped to the start of the recording.");

    var frozen = new MicrophoneCaptureTimeline();
    frozen.Observe(Ticks(20d), 0L, 1d);
    frozen.Observe(Ticks(20.5d), 500_000L, 1d);
    MicrophoneTimeline frozenMap = frozen.Build(Ticks(12d), frozenStart: true);
    Assert(
      frozenMap.AudibleFromUs == 8_000_000L - MicrophoneCaptureTimeline.FrozenStartPrerollUs,
      "The EnhancedCountdown wait remained audible in the replay."
    );
  }

  private static void TestCaptureBoundary()
  {
    // A failed frozen start can have no conductor observation, or several
    // at the same position before the song really starts.
    foreach (double rate in new[] { 0d, 1d, 1.2d, 4d })
    {
      var audio = new MicrophoneCaptureTimeline();
      var video = new WebcamCaptureTimeline();
      if (rate > 0d)
      {
        audio.Observe(Ticks(11d), 0, rate);
        video.Observe(new CaptureTimelineAnchor(Ticks(11d), 0, rate));
      }
      var death = new CaptureTimelineAnchor(Ticks(11.8d), 0, 1d);
      audio.Finish(death);
      video.Finish(death);
      MicrophoneTimeline map = audio.Build(Ticks(10d), frozenStart: true);
      var camera = new WebcamRecording { CaptureStartTimestampTicks = Ticks(10.05d) };
      video.ApplyTo(camera);
      Assert(map.Points.Length == 1 && camera.Timeline.Length == 1, "Stale zero-time anchors survived a death.");
      Assert(map.Points[0].GameplayRate == 1 && camera.GameplayRate == 1, "A death at zero retained gameplay pitch.");
      Assert(map.AudibleFromUs == 1_700_000L, "The frozen wait was not trimmed relative to the committed death.");
      Assert(
        MicrophoneCaptureTimeline.ToCaptureStartOffsetUs(map) == -1_800_000L
          && camera.CaptureStartOffsetUs == -1_750_000L,
        "Media did not use the same death clock or lost its real start difference."
      );
    }

    // The last observed frame can be ahead of the hit that ended gameplay.
    var mic = new MicrophoneCaptureTimeline();
    var cam = new WebcamCaptureTimeline();
    mic.Observe(Ticks(10), 0, 2d);
    mic.Observe(Ticks(10.51), 1_020_000, 2d);
    cam.Observe(new CaptureTimelineAnchor(Ticks(10), 0, 2d));
    cam.Observe(new CaptureTimelineAnchor(Ticks(10.51), 1_020_000, 2d));
    var boundary = new CaptureTimelineAnchor(Ticks(10.5), 1_000_000, 1d);
    mic.Finish(boundary);
    cam.Finish(boundary);
    var clip = new WebcamRecording { CaptureStartTimestampTicks = Ticks(10) };
    cam.ApplyTo(clip);
    Assert(
      clip.Timeline.Last().GameplayRate == 1 && clip.Timeline.Last().VideoTimeUs == 500_000,
      "A late pitched observation overrode the camera's death anchor."
    );
    Assert(
      MicrophoneTimelineMap.ToAudioTimeUs(mic.Build(Ticks(10), false), 1_500_000) == 1_000_000,
      "A late pitched observation overrode the microphone's death anchor."
    );
  }

  private static void TestMicrophoneTimelineCursor()
  {
    var map = new MicrophoneTimeline
    {
      Points = new[]
      {
        new MicrophoneTimelinePoint
        {
          TimelineTimeUs = 0L,
          AudioTimeUs = 1_000_000L,
          GameplayRate = 1d,
          StartsSection = true,
        },
        new MicrophoneTimelinePoint
        {
          TimelineTimeUs = 2_000_000L,
          AudioTimeUs = 3_000_000L,
          GameplayRate = 1d,
        },
        new MicrophoneTimelinePoint
        {
          TimelineTimeUs = 3_000_000L,
          AudioTimeUs = 9_000_000L,
          GameplayRate = 1d,
          StartsSection = true,
        },
      },
    };
    var cursor = new MicrophoneAudioTimelineCursor(map);
    Assert(
      cursor.TryMap(500_000d, out double countdown) && Math.Abs(countdown + 500_000d) < 1d,
      "Pre-roll audio moved."
    );
    Assert(cursor.TryMap(2_500_000d, out double gameplay) && Math.Abs(gameplay - 1_500_000d) < 1d, "Audio moved.");
    Assert(!cursor.TryMap(6_000_000d, out _), "Paused audio was drawn on the timeline.");
    Assert(
      cursor.TryMap(9_500_000d, out double resumed) && Math.Abs(resumed - 3_500_000d) < 1d,
      "Resumed audio moved."
    );
  }

  private static void TestMicrophoneTimelineTrack(string root)
  {
    // One second of audio per sample value: 0-2 s gameplay, 2-5 s paused, then
    // gameplay again. The first 0.5 s is an EnhancedCountdown wait.
    string source = Path.Combine(root, "timeline-track-source.wav");
    string destination = Path.Combine(root, "timeline-track.wav");
    File.Delete(destination);
    const int frames = 48000 * 7;
    using (var stream = new FileStream(source, FileMode.Create, FileAccess.ReadWrite))
    {
      Pcm16WavWriter.WriteHeader(stream, 0L);
      var bytes = new byte[frames * 2];
      for (int frame = 0; frame < frames; frame++)
      {
        short value = (short)(frame / 48000 + 1);
        bytes[frame * 2] = (byte)value;
        bytes[frame * 2 + 1] = (byte)(value >> 8);
      }
      stream.Write(bytes, 0, bytes.Length);
      Pcm16WavWriter.WriteHeader(stream, frames);
    }

    var recording = new StoredMicrophoneRecording
    {
      FilePath = source,
      Format = "wav/pcm16",
      SampleRate = 48000,
      Channels = 1,
      FrameCount = frames,
      ByteLength = new FileInfo(source).Length,
      Timeline = new MicrophoneTimeline
      {
        Points = new[]
        {
          new MicrophoneTimelinePoint
          {
            TimelineTimeUs = 0L,
            AudioTimeUs = 600_000L,
            GameplayRate = 1d,
            StartsSection = true,
          },
          new MicrophoneTimelinePoint
          {
            TimelineTimeUs = 1_400_000L,
            AudioTimeUs = 5_000_000L,
            GameplayRate = 1d,
            StartsSection = true,
          },
        },
        AudibleFromUs = 500_000L,
      },
    };
    Assert(MicrophoneTimelineTrack.NeedsRewrite(recording), "A paused recording was exported unchanged.");
    long written = MicrophoneTimelineTrack.Rewrite(recording, destination, CancellationToken.None);
    Assert(written == frames - 48000 * 3, "The paused audio was not cut from the render track.");

    byte[] output = File.ReadAllBytes(destination);
    short At(double seconds)
    {
      int offset = 44 + (int)(seconds * 48000) * 2;
      return (short)(output[offset] | (output[offset + 1] << 8));
    }
    Assert(At(0.25d) == 0, "The frozen-start wait was audible in the render track.");
    Assert(At(0.75d) == 1, "Audio after the first input was silenced.");
    Assert(At(1.5d) == 2, "Gameplay audio before the pause moved.");
    Assert(At(2.5d) == 6, "Gameplay audio after the pause was not joined to the timeline.");

    recording.Timeline = new MicrophoneTimeline
    {
      Points = new[]
      {
        new MicrophoneTimelinePoint
        {
          TimelineTimeUs = 0L,
          AudioTimeUs = 600_000L,
          GameplayRate = 1d,
          StartsSection = true,
        },
      },
    };
    Assert(!MicrophoneTimelineTrack.NeedsRewrite(recording), "A continuous recording was rewritten.");
  }

  private static void TestReplayMicrophoneClock()
  {
    Assert(
      ReplayMicrophoneClock.ApplyLatencyCorrection(-1_000_000L, 100_000L) == -1_100_000L,
      "Positive microphone latency did not advance playback."
    );
    Assert(
      ReplayMicrophoneClock.ApplyLatencyCorrection(-1_000_000L, -100_000L) == -900_000L,
      "Negative microphone latency did not delay playback."
    );
    Assert(ReplayMicrophoneClock.ToFrame(500_000, 1d, 0L, 48000, 100000) == 24000, "100% mic clock is wrong.");
    Assert(ReplayMicrophoneClock.ToFrame(500_000, 2d, 0L, 48000, 100000) == 12000, "Pitched mic clock is wrong.");
    Assert(
      ReplayMicrophoneClock.ToFrame(500_000, 1d, 100_000L, 48000, 100000) == 19200,
      "Mic capture offset is wrong."
    );
    Assert(ReplayMicrophoneClock.ToFrame(50_000, 1d, 100_000L, 48000, 100000) == 0, "Pre-roll was not clamped.");
    Assert(ReplayMicrophoneClock.ToFrame(5_000_000, 1d, 0L, 48000, 1000) == 1000, "Mic end was not clamped.");
    Assert(ReplayMicrophoneClock.ToFrame(500_000, 0d, 0L, 48000, 100000) == 24000, "Invalid pitch fallback is wrong.");
    Assert(
      ReplayMicrophoneClock.ToFrame(-500_000, 1d, -1_000_000L, 48000, 100000) == 24000,
      "Countdown microphone pre-roll is wrong."
    );
    Assert(
      ReplayMicrophoneClock.ToFrame(0L, 2d, -1_000_000L, 48000, 100000) == 48000,
      "Pitched gameplay start did not preserve microphone pre-roll."
    );
    Assert(
      ReplayMicrophoneClock.ToFrame(2_000_000L, 2d, -1_000_000L, 48000, 200000, 2_000_000L) == 96000,
      "Won transition microphone frame is wrong."
    );
    Assert(
      ReplayMicrophoneClock.ToFrame(2_500_000L, 2d, -1_000_000L, 48000, 200000, 2_000_000L) == 120000,
      "Won microphone clock was not continuous."
    );
    Assert(
      ReplayMicrophoneClock.ToFrame(0L, 1d, -900_000L, 48000, 100000) == 43200,
      "User offset and microphone pre-roll composition is wrong."
    );

    var physicalInputSnapshot = new ReplayPlaybackSnapshot(500_000L, 1d, 1d, null, paused: false);
    long physicalInputFrame = ReplayMicrophoneClock.ToFrame(physicalInputSnapshot, 0L, 48000, 100000);
    var pausedSnapshot = new ReplayPlaybackSnapshot(500_000L, 1d, 1d, null, paused: true);
    Assert(
      ReplayMicrophoneClock.ToFrame(pausedSnapshot, 0L, 48000, 100000) == physicalInputFrame,
      "Pause state changed the canonical microphone frame."
    );
    var pitchedSnapshot = new ReplayPlaybackSnapshot(500_000L, 2d, 2d, null, paused: false);
    Assert(
      ReplayMicrophoneClock.ToFrame(pitchedSnapshot, 0L, 48000, 100000) == 12000,
      "Playback snapshot did not preserve pitched real time."
    );
    var wonSnapshot = new ReplayPlaybackSnapshot(2_500_000L, 1d, 2d, 2_000_000L, paused: false);
    Assert(
      ReplayMicrophoneClock.ToFrame(wonSnapshot, -1_000_000L, 48000, 200000) == 120000,
      "Playback snapshot did not switch to real time after won."
    );

    // ADOFAI judges input against song audio mixed one input offset earlier. A
    // calibrated click must be mixed with that audio, not one offset later.
    var legacyRecording = new StoredMicrophoneRecording { CaptureStartOffsetUs = -1_000_000L };
    var offsetSnapshot = new ReplayPlaybackSnapshot(500_000L, 1d, 1d, null, false, true, 10d, 80_000L);
    Assert(
      Math.Abs(MicrophonePlaybackClock.ToAudioTimeUs(legacyRecording, offsetSnapshot, 500_000L, 20_000L) - 1_600_000d)
        < 1d,
      "The game input offset did not move microphone playback to the judged position."
    );
    var mappedRecording = new StoredMicrophoneRecording
    {
      CaptureStartOffsetUs = -1_000_000L,
      Timeline = new MicrophoneTimeline
      {
        Points = new[]
        {
          new MicrophoneTimelinePoint
          {
            TimelineTimeUs = 0L,
            AudioTimeUs = 1_000_000L,
            GameplayRate = 1d,
            StartsSection = true,
          },
        },
        AudibleFromUs = 900_000L,
      },
    };
    Assert(
      Math.Abs(MicrophonePlaybackClock.ToAudioTimeUs(mappedRecording, offsetSnapshot, 500_000L, 20_000L) - 1_600_000d)
        < 1d,
      "Timeline-mapped playback ignored the game input offset."
    );
    Assert(
      MicrophonePlaybackClock.AudibleFromFrame(mappedRecording, 48000) == 43200,
      "The audible start frame is wrong."
    );
    Assert(MicrophonePlaybackClock.AudibleFromFrame(legacyRecording, 48000) == 0L, "Old recordings were muted.");

    var dspSnapshot = new ReplayPlaybackSnapshot(1_000_000L, 1.5d, 1.5d, null, false, true, 20d, 0L);
    Assert(dspSnapshot.TimelineTimeAtDspUs(20.1d) == 1_150_000L, "DSP-scheduled timeline position is wrong.");
    Assert(
      new ReplayPlaybackSnapshot(1_000_000L, 1d, 1d, null, paused: false).TimelineTimeAtDspUs(21d) == 1_000_000L,
      "A snapshot without a DSP time extrapolated."
    );

    Assert(
      !ReplayMicrophonePlaybackDecisions.ShouldReanchor(48_000d, 48_500d, 1_440),
      "A schedule within the resync threshold was moved."
    );
    Assert(
      ReplayMicrophonePlaybackDecisions.ShouldReanchor(288_000d, 48_500d, 1_440),
      "A schedule playing across a recorded pause was not moved."
    );

    Assert(
      MicrophoneCaptureChunking.RefineStartTimestamp(1_000L, 2_000L, 48_000, 48_000, 1_000L) == 1_000L,
      "A later device reading moved the first sample later."
    );
    Assert(
      MicrophoneCaptureChunking.RefineStartTimestamp(1_000L, 1_900L, 48_000, 48_000, 1_000L) == 900L,
      "A tighter device reading did not refine the first sample."
    );
  }

  // Each frame of the test recording holds its own index (mod 30000), so a
  // rendered sample tells which WAV frame was played.
  private static float RampSample(double frame) => (float)(frame % 30_000d) / 32768f;

  private static byte[] CreateRampPcm(int frames, int channels)
  {
    byte[] pcm = new byte[frames * channels * 2];
    for (int frame = 0; frame < frames; frame++)
    {
      short value = (short)(frame % 30_000);
      for (int channel = 0; channel < channels; channel++)
      {
        int index = (frame * channels + channel) * 2;
        pcm[index] = (byte)value;
        pcm[index + 1] = (byte)(value >> 8);
      }
    }
    return pcm;
  }

  private static ReplayMicrophoneRenderer CreateRampRenderer(
    int frames,
    int channels,
    int outputSampleRate,
    out Pcm16PrefetchBuffer prefetch,
    Stream stream = null
  )
  {
    stream ??= new MemoryStream(CreateRampPcm(frames, channels));
    prefetch = new Pcm16PrefetchBuffer(stream, 0, stream.Length, 48_000 * channels * 2);
    return new ReplayMicrophoneRenderer(prefetch, 48_000, channels, frames, outputSampleRate, 4_800);
  }

  // The prefetch reads in 64 KB chunks; wait until its ring is full so a test
  // does not depend on how far the reader got.
  private static void PrimeAndWait(ReplayMicrophoneRenderer renderer, Pcm16PrefetchBuffer prefetch, long frame)
  {
    renderer.Prime(frame);
    Assert(WaitUntilReady(prefetch, prefetch.Generation, prefetch.Capacity), "The microphone prefetch never filled.");
  }

  private static bool RenderWhenReady(
    ReplayMicrophoneRenderer renderer,
    double dspTime,
    float[] data,
    int channels,
    bool continuous
  )
  {
    for (int attempt = 0; attempt < 2_000; attempt++)
    {
      if (renderer.TryRender(dspTime, data, channels, continuous))
        return true;
      System.Threading.Thread.Sleep(1);
    }
    return false;
  }

  private static void TestReplayMicrophoneRenderer()
  {
    const int block = 256;
    const double blockSeconds = block / 48_000d;

    // A middle-of-level start (Windows 2026-11-07: frame 35490) plays that
    // exact frame at the chunk's DSP time, then continues chunk by chunk.
    using (ReplayMicrophoneRenderer renderer = CreateRampRenderer(600_000, 1, 48_000, out var prefetch))
    {
      PrimeAndWait(renderer, prefetch, 35_490 - 960);
      renderer.Publish(new ReplayMicrophoneSchedule(10d, 35_490d));
      float[] data = new float[block];
      Assert(RenderWhenReady(renderer, 10d, data, 1, continuous: false), "The first chunk was never ready.");
      Assert(
        data[0] == RampSample(35_490) && data[block - 1] == RampSample(35_490 + block - 1),
        "A middle-of-level start did not play its scheduled frame on its DSP time."
      );
      Assert(RenderWhenReady(renderer, 10d + blockSeconds, data, 1, continuous: true), "The next chunk was not ready.");
      Assert(data[0] == RampSample(35_490 + block), "The next chunk did not continue where the previous one ended.");

      // A continuous chunk follows the previous sample, not the clock's rounding.
      Assert(
        RenderWhenReady(renderer, 10d + 2 * blockSeconds + 0.0005d, data, 1, continuous: true),
        "Chunk not ready."
      );
      Assert(data[0] == RampSample(35_490 + 2 * block), "DSP time rounding made a continuous chunk jump.");

      // A new run starts on the frame for its own time.
      Assert(RenderWhenReady(renderer, 20d, data, 1, continuous: false), "The chunk after a jump was never ready.");
      double expected = 35_490d + 10d * 48_000d;
      Assert(
        data[0] == RampSample(expected) && data[block - 1] == RampSample(expected + block - 1),
        "A new run did not start at the frame for its time."
      );
      Assert(renderer.TakeStats().PrefetchSeeks >= 1, "The jump did not move the prefetch.");

      renderer.Publish(null);
      Assert(!renderer.TryRender(21d, data, 1, continuous: false), "A chunk was rendered without a schedule.");
    }

    // A mono recording fills both speakers, and the volume scales it.
    using (ReplayMicrophoneRenderer renderer = CreateRampRenderer(96_000, 1, 48_000, out var prefetch))
    {
      PrimeAndWait(renderer, prefetch, 0);
      renderer.Gain = 2f;
      renderer.Publish(new ReplayMicrophoneSchedule(5d, 1_000d));
      float[] stereo = new float[block * 2];
      Assert(RenderWhenReady(renderer, 5d, stereo, 2, continuous: false), "The mono chunk was never ready.");
      Assert(
        stereo[0] == RampSample(1_000) * 2f && stereo[1] == stereo[0] && stereo[2] == RampSample(1_001) * 2f,
        "A mono recording was not played on both speakers at its volume."
      );
    }

    // The wait of an EnhancedCountdown frozen start stays silent.
    using (ReplayMicrophoneRenderer renderer = CreateRampRenderer(96_000, 1, 48_000, out var prefetch))
    {
      PrimeAndWait(renderer, prefetch, 0);
      renderer.AudibleFromFrame = 1_100;
      renderer.Publish(new ReplayMicrophoneSchedule(5d, 1_000d));
      float[] data = new float[block];
      Assert(RenderWhenReady(renderer, 5d, data, 1, continuous: false), "The frozen-start chunk was never ready.");
      Assert(
        data[99] == 0f && data[100] == RampSample(1_100),
        "The frozen-start wait was played, or the first audible frame was not."
      );
    }

    // A stereo recording keeps its channels.
    using (ReplayMicrophoneRenderer renderer = CreateRampRenderer(96_000, 2, 48_000, out var prefetch))
    {
      PrimeAndWait(renderer, prefetch, 0);
      renderer.Publish(new ReplayMicrophoneSchedule(5d, 2_000d));
      float[] stereo = new float[block * 2];
      Assert(RenderWhenReady(renderer, 5d, stereo, 2, continuous: false), "The stereo chunk was never ready.");
      Assert(
        stereo[0] == RampSample(2_000) && stereo[1] == RampSample(2_000) && stereo[2] == RampSample(2_001),
        "A stereo recording was not played frame by frame."
      );
    }

    // A 44.1 kHz output reads the 48 kHz recording at its own rate.
    using (ReplayMicrophoneRenderer renderer = CreateRampRenderer(96_000, 1, 44_100, out var prefetch))
    {
      PrimeAndWait(renderer, prefetch, 0);
      renderer.Publish(new ReplayMicrophoneSchedule(5d, 3_000d));
      float[] data = new float[block];
      Assert(RenderWhenReady(renderer, 5d, data, 1, continuous: false), "The resampled chunk was never ready.");
      double step = 48_000d / 44_100d;
      Assert(
        Math.Abs(data[0] - RampSample(3_000)) < 1e-5f && Math.Abs(data[100] - RampSample(3_000 + 100 * step)) < 1e-5f,
        "A different output rate did not resample the recording on the schedule."
      );
    }

    // A file shorter than its header says still plays what it holds.
    var truncated = new MemoryStream(CreateRampPcm(1_000, 1));
    using (ReplayMicrophoneRenderer renderer = CreateRampRenderer(2_000, 1, 48_000, out var prefetch, truncated))
    {
      renderer.Prime(0);
      renderer.Publish(new ReplayMicrophoneSchedule(5d, 900d));
      float[] data = new float[block];
      Assert(RenderWhenReady(renderer, 5d, data, 1, continuous: false), "A truncated file stalled the queue.");
      Assert(data[99] == RampSample(999) && data[100] == 0f, "A truncated file did not end in silence.");
      Assert(renderer.TakeStats().MissingFrames == block - 100, "The missing frames were not counted.");
    }
  }

  private sealed class FakeMicrophoneVoice : IReplayMicrophoneVoice
  {
    public readonly List<(double Start, float First, float Last)> Plays = new();
    public bool Playing;
    public double? EndTime;
    public int Stops;

    public bool IsPlaying => Playing;
    public int PositionFrames { get; set; }

    public void Play(float[] samples, double startDspTime)
    {
      Plays.Add((startDspTime, samples[0], samples[samples.Length - 2]));
      Playing = true;
      EndTime = null;
    }

    public void EndAt(double dspTime) => EndTime = dspTime;

    public void Stop()
    {
      Stops++;
      Playing = false;
    }
  }

  // Holds the prefetch's reads back, so a test can see a chunk that is not ready.
  private sealed class GatedStream : MemoryStream
  {
    public readonly ManualResetEventSlim Gate = new ManualResetEventSlim(true);

    public GatedStream(byte[] data)
      : base(data) { }

    public override int Read(byte[] buffer, int offset, int count)
    {
      Gate.Wait(5_000);
      return base.Read(buffer, offset, count);
    }
  }

  private sealed class ChunkQueueFixture : IDisposable
  {
    public const int ChunkFrames = 9_600;
    public const double ChunkSeconds = 0.2d;
    public const double Lead = 0.06d;

    public readonly ReplayMicrophoneRenderer Renderer;
    public readonly Pcm16PrefetchBuffer Prefetch;
    public readonly FakeMicrophoneVoice[] Voices =
    {
      new FakeMicrophoneVoice(),
      new FakeMicrophoneVoice(),
      new FakeMicrophoneVoice(),
      new FakeMicrophoneVoice(),
    };
    public readonly ReplayMicrophoneChunkQueue Queue;
    public readonly double Start;

    public ChunkQueueFixture(Stream stream = null)
    {
      Renderer = CreateRampRenderer(400_000, 1, 48_000, out Prefetch, stream);
      Renderer.Prime(0);
      Renderer.Publish(new ReplayMicrophoneSchedule(10d, 1_000d));
      Queue = new ReplayMicrophoneChunkQueue(
        Renderer,
        Array.ConvertAll(Voices, voice => (IReplayMicrophoneVoice)voice),
        ChunkFrames,
        2,
        48_000,
        Lead
      );
      Queue.WatchNextStart();
      PumpUntilPlayed(10d, 4);
      Start = Voices[0].Plays[0].Start;
    }

    public int PlayCount => Voices.Sum(voice => voice.Plays.Count);

    public void PumpUntilPlayed(double now, int plays)
    {
      for (int attempt = 0; attempt < 2_000 && PlayCount < plays; attempt++)
      {
        Queue.Pump(now);
        if (PlayCount < plays)
          System.Threading.Thread.Sleep(1);
      }
      Assert(PlayCount >= plays, "The microphone queue did not schedule its chunk.");
    }

    public void Dispose() => Renderer.Dispose();
  }

  private static void TestReplayMicrophoneChunkQueue()
  {
    const double chunk = ChunkQueueFixture.ChunkSeconds;
    const int chunkFrames = ChunkQueueFixture.ChunkFrames;
    const double lead = ChunkQueueFixture.Lead;

    using (var fixture = new ChunkQueueFixture())
    {
      double start = fixture.Start;
      Assert(
        start >= 10d + lead && start < 10d + lead + 2d / 48_000d,
        "A new run did not start one lead after the clock."
      );
      double startSample = start * 48_000d;
      Assert(
        Math.Abs(startSample - Math.Floor(startSample) - 0.25d) < 1e-3d,
        "A run start can round to different samples."
      );

      // Chunks follow each other exactly, in time and in recorded samples.
      double firstFrame = Math.Round(1_000d + (start - 10d) * 48_000d);
      for (int i = 0; i < 4; i++)
      {
        var play = fixture.Voices[i].Plays[0];
        Assert(Math.Abs(play.Start - (start + i * chunk)) < 1e-9d, "Queued chunks do not join on the audio clock.");
        Assert(play.First == RampSample(firstFrame + i * chunkFrames), "A queued chunk skipped recorded samples.");
        Assert(
          play.Last == RampSample(firstFrame + i * chunkFrames + chunkFrames - 1),
          "A queued chunk ended on the wrong sample."
        );
      }

      // A full queue waits for a voice instead of cutting one off.
      fixture.Queue.Pump(start + 0.01d);
      Assert(fixture.PlayCount == 4, "A full queue scheduled another chunk.");
      Assert(fixture.Voices[0].Stops == 0, "A full queue stopped a playing chunk.");

      // The finished voice carries the next chunk, after its stop has settled.
      fixture.Queue.Pump(start + chunk + 0.04d);
      Assert(fixture.PlayCount == 4, "A voice was rewritten right after it finished.");
      fixture.PumpUntilPlayed(start + chunk + 0.06d, 5);
      var fifth = fixture.Voices[0].Plays[1];
      Assert(Math.Abs(fifth.Start - (start + 4 * chunk)) < 1e-9d, "The refilled voice left a gap.");
      Assert(fifth.First == RampSample(firstFrame + 4 * chunkFrames), "The refilled voice skipped recorded samples.");

      fixture.Voices[0].PositionFrames = 0;
      Assert(!fixture.Queue.TryMeasureStart(start + 0.01d, out _), "The start was measured too early.");
    }

    // The start check compares the voice's position with the clock.
    using (var fixture = new ChunkQueueFixture())
    {
      double now = fixture.Start + 0.03d;
      fixture.Voices[0].PositionFrames = (int)Math.Round(0.03d * 48_000d) + 48;
      Assert(
        fixture.Queue.TryMeasureStart(now, out double error) && Math.Abs(error - 0.001d) < 1e-4d,
        "The start error was not measured."
      );
      Assert(!fixture.Queue.TryMeasureStart(now, out _), "The start error was measured twice.");
    }

    // A moved schedule replaces later chunks, and the playing audio runs up to it.
    using (var fixture = new ChunkQueueFixture())
    {
      double now = fixture.Start + 0.15d;
      fixture.Renderer.Publish(new ReplayMicrophoneSchedule(now, 9_000d));
      fixture.Queue.Restart();
      fixture.PumpUntilPlayed(now, 5);
      double newStart = fixture.Voices[2].Plays[1].Start;
      Assert(Math.Abs(newStart - (now + lead)) < 2d / 48_000d, "A restarted run did not start one lead ahead.");
      Assert(fixture.Voices[1].EndTime == newStart, "The playing chunk did not run up to the new run.");
      Assert(fixture.Voices[0].EndTime == null && fixture.Voices[0].Stops == 0, "A finishing chunk was cut.");
      Assert(!fixture.Voices[3].Playing, "A chunk of the old run stayed queued.");
      Assert(
        fixture.Voices[2].Plays[1].First == RampSample(Math.Round(9_000d + (newStart - now) * 48_000d)),
        "The new run did not start at its scheduled frame."
      );
    }

    // Until the new position is read, the queued audio is left alone.
    var gated = new GatedStream(CreateRampPcm(400_000, 1));
    using (var fixture = new ChunkQueueFixture(gated))
    {
      gated.Gate.Reset();
      double now = fixture.Start + 0.05d;
      fixture.Renderer.Publish(new ReplayMicrophoneSchedule(now, 300_000d));
      fixture.Queue.Restart();
      for (int i = 0; i < 5; i++)
        fixture.Queue.Pump(now);
      Assert(fixture.PlayCount == 4, "A chunk was scheduled before its data was read.");
      Assert(fixture.Voices.All(voice => voice.Stops == 0 && voice.EndTime == null), "Waiting cut the queued audio.");
      gated.Gate.Set();
      fixture.PumpUntilPlayed(now, 5);
    }

    // Stopping is immediate. Only a voice that was heard waits before reuse.
    using (var fixture = new ChunkQueueFixture())
    {
      double now = fixture.Start + 0.01d;
      fixture.Queue.Stop(now);
      Assert(fixture.Voices.All(voice => !voice.Playing), "Stopping left a chunk playing.");
      fixture.Renderer.Publish(new ReplayMicrophoneSchedule(now, 1_000d));
      fixture.PumpUntilPlayed(now, 5);
      Assert(fixture.Voices[0].Plays.Count == 1, "The voice that was just playing was rewritten.");
    }

    // A long stall runs the queue out; playback restarts at the current time.
    using (var fixture = new ChunkQueueFixture())
    {
      double now = fixture.Start + 10d;
      fixture.PumpUntilPlayed(now, 5);
      double restart = fixture.Voices[0].Plays[1].Start;
      Assert(restart >= now + lead && restart < now + lead + 2d / 48_000d, "An underrun scheduled in the past.");
      Assert(fixture.Queue.TakeStats().Underruns == 1, "The underrun was not counted once.");
    }

    // A voice that stops on its own, as after a device change, restarts the queue.
    using (var fixture = new ChunkQueueFixture())
    {
      double now = fixture.Start + chunk + 0.06d;
      fixture.Voices[1].Playing = false;
      fixture.PumpUntilPlayed(now, 5);
      Assert(fixture.Voices.All(voice => voice.Stops >= 1), "A lost voice did not clear the queue.");
      ReplayMicrophoneQueueStats stats = fixture.Queue.TakeStats();
      Assert(stats.LostVoices == 1 && stats.Chunks == 5, "The lost voice was not counted.");
    }
  }

  private static void TestCalibrationSettings(string root)
  {
    string legacyPath = Path.Combine(root, "legacy-settings.json");
    File.WriteAllText(legacyPath, "{\"Setting\":{\"AutoRecord\":false}}");
    TUFReplaySetting legacy = TUFReplaySetting.Load(legacyPath);
    Assert(!legacy.AutoRecord, "Legacy AutoRecord setting was not loaded.");
    Assert(legacy.MicrophoneEnabled, "Legacy microphone access did not default to enabled.");
    Assert(legacy.MicrophoneOffsetMs == 0, "Legacy calibration offset default is incorrect.");
    Assert(legacy.MicrophoneVolumeDb == 0, "Legacy calibration volume default is incorrect.");

    string offsetPath = Path.Combine(root, "legacy-offset-settings.json");
    File.WriteAllText(offsetPath, "{\"Setting\":{\"MicrophoneOffsetMs\":-80}}");
    TUFReplaySetting migratedOffset = TUFReplaySetting.Load(offsetPath);
    Assert(migratedOffset.MicrophoneOffsetMs == 80, "Legacy microphone offset sign was not migrated.");
    Assert(
      migratedOffset.MicrophoneOffsetConventionVersion == TUFReplaySetting.CurrentMicrophoneOffsetConventionVersion,
      "Microphone offset convention version was not migrated."
    );
    migratedOffset.Save(offsetPath);
    Assert(TUFReplaySetting.Load(offsetPath).MicrophoneOffsetMs == 80, "Microphone offset sign migrated twice.");

    string percentPath = Path.Combine(root, "percent-settings.json");
    File.WriteAllText(percentPath, "{\"Setting\":{\"MicrophoneVolumePercent\":200}}");
    Assert(TUFReplaySetting.Load(percentPath).MicrophoneVolumeDb == 6, "Legacy percent volume was not migrated.");

    string integerGainPath = Path.Combine(root, "integer-gain-settings.json");
    File.WriteAllText(integerGainPath, "{\"Setting\":{\"MicrophoneVolumeDb\":7}}");
    Assert(TUFReplaySetting.Load(integerGainPath).MicrophoneVolumeDb == 7d, "Integer gain settings did not load.");
    string fractionalGainPath = Path.Combine(root, "fractional-gain-settings.json");
    File.WriteAllText(fractionalGainPath, "{\"Setting\":{\"MicrophoneVolumeDb\":-12.34}}");
    Assert(
      TUFReplaySetting.Load(fractionalGainPath).MicrophoneVolumeDb == -12.3d,
      "Gain was not rounded to OBS's 0.1 dB step."
    );

    string disabledPath = Path.Combine(root, "disabled-microphone-settings.json");
    var disabled = new TUFReplaySetting { MicrophoneEnabled = false, MicrophoneDeviceId = "saved-device" };
    disabled.Save(disabledPath);
    TUFReplaySetting reloadedDisabled = TUFReplaySetting.Load(disabledPath);
    Assert(!reloadedDisabled.MicrophoneEnabled, "Disabled microphone access was not persisted.");
    Assert(reloadedDisabled.MicrophoneDeviceId == "saved-device", "Disabled microphone access lost its device.");

    legacy.MicrophoneOffsetMs = 999;
    legacy.MicrophoneVolumeDb = -50;
    legacy.Normalize();
    Assert(legacy.MicrophoneOffsetMs == TUFReplaySetting.MaxMicrophoneOffsetMs, "Calibration offset was not clamped.");
    Assert(legacy.MicrophoneVolumeDb == TUFReplaySetting.MinMicrophoneVolumeDb, "Calibration volume was not clamped.");
    Assert(TUFReplaySetting.MinMicrophoneVolumeDb == -30d, "Gain minimum does not match OBS's Gain filter.");
    Assert(TUFReplaySetting.MaxMicrophoneVolumeDb == 30d, "Gain maximum does not match OBS's Gain filter.");
    Assert(MicrophoneGain.Normalize(3.46d) == 3.5d, "Gain did not round to 0.1 dB.");
    Assert(MicrophoneGain.Normalize(0.3d) == 0.3d, "Gain kept binary rounding residue.");
    Assert(BitConverter.DoubleToInt64Bits(MicrophoneGain.Normalize(-0.04d)) == 0L, "Gain kept a negative zero.");
    Assert(MicrophoneGain.Normalize(double.NaN) == 0d, "Invalid gain did not fall back to 0 dB.");
    Assert(MicrophoneGain.Normalize(double.PositiveInfinity) == 30d, "Infinite gain was not clamped.");
    Assert(MicrophoneGain.FromDecibels(double.NaN) == 0f, "A non-finite gain was not silent like OBS.");
    Assert(Math.Abs(MicrophoneGain.FromDecibels(-30) - 0.031622775f) < 0.0000001f, "-30 dB gain is incorrect.");
    Assert(Math.Abs(MicrophoneGain.FromDecibels(0.1) - 1.0115794f) < 0.000001f, "+0.1 dB gain is incorrect.");
    Assert(Math.Abs(MicrophoneGain.FromDecibels(-20) - 0.1f) < 0.0001f, "-20 dB gain is incorrect.");
    Assert(Math.Abs(MicrophoneGain.FromDecibels(0) - 1f) < 0.0001f, "0 dB gain is incorrect.");
    Assert(Math.Abs(MicrophoneGain.FromDecibels(20) - 10f) < 0.0001f, "+20 dB gain is incorrect.");
    Assert(Math.Abs(MicrophoneGain.FromDecibels(30) - 31.622776f) < 0.0001f, "+30 dB gain is incorrect.");

    string timingPath = Path.Combine(root, "timing-settings.json");
    TUFReplaySettingStore.Initialize(timingPath);
    MicrophoneTimingSettingsState timing = MicrophoneTimingSettingsService.SetOffset(999);
    Assert(timing.MicrophoneOffsetMs == TUFReplaySetting.MaxMicrophoneOffsetMs, "Timing offset was not clamped.");
    TUFReplaySetting persistedTiming = TUFReplaySetting.Load(timingPath);
    Assert(persistedTiming.MicrophoneOffsetMs == timing.MicrophoneOffsetMs, "Timing offset was not persisted.");
  }

  private static void TestMicrophoneVolume(string root)
  {
    Assert(MicrophoneVolume.Default.Multiplier == 1f, "The default microphone volume is not 0 dB.");
    Assert(default(MicrophoneVolume).Multiplier == 1f, "An unset microphone volume is not 0 dB.");
    Assert(MicrophoneVolume.Create(20, off: true).Multiplier == 0f, "An Off microphone volume was audible.");
    Assert(MicrophoneVolume.Create(-50, off: false).Decibels == -30d, "Microphone volume was not clamped to -30 dB.");
    Assert(MicrophoneVolume.Create(100, off: false).Decibels == 30d, "Microphone volume was not clamped to +30 dB.");
    Assert(MicrophoneVolume.Create(-12.34, off: false).Decibels == -12.3d, "Microphone volume was not rounded.");
    Assert(
      Math.Abs(MicrophoneVolume.Create(6, off: false).Multiplier - MicrophoneGain.FromDecibels(6)) < 1e-7f,
      "Microphone volume did not use OBS's Gain-filter curve."
    );

    int off = MicrophoneVolumeMenu.OffStep;
    int min = MicrophoneVolumeMenu.MinStep;
    int max = MicrophoneVolumeMenu.MaxStep;
    int big = MicrophoneVolumeMenu.ChangeBy;
    int small = MicrophoneVolumeMenu.ChangeBySmall;
    Assert(min == -300 && max == 300 && off == -301, "Microphone volume steps do not cover -30..+30 dB and Off.");
    Assert(big == 50 && small == 10, "Microphone volume does not step 5 dB, or 1 dB with Shift.");
    Assert(MicrophoneVolumeMenu.Move(0, big) == 50, "A 5 dB step was not applied.");
    Assert(MicrophoneVolumeMenu.Move(0, -small) == -10, "A 1 dB step was not applied.");
    Assert(MicrophoneVolumeMenu.Move(-123, big) == -73, "A step lost a 0.1 dB value saved by an older build.");
    Assert(MicrophoneVolumeMenu.Move(-270, -big) == min, "A 5 dB step skipped past the minimum.");
    Assert(MicrophoneVolumeMenu.Move(min, -big) == off, "Stepping below the minimum did not turn it off.");
    Assert(MicrophoneVolumeMenu.Move(min, -small) == off, "A 1 dB step below the minimum did not turn it off.");
    Assert(MicrophoneVolumeMenu.Move(off, -big) == off, "Off moved further down.");
    Assert(MicrophoneVolumeMenu.Move(off, small) == min, "Stepping up from Off did not start at the minimum.");
    Assert(MicrophoneVolumeMenu.Move(270, big) == max, "Microphone volume went past the maximum.");
    Assert(MicrophoneVolumeMenu.Move(12, 0) == 12, "A refresh moved the microphone volume.");

    Assert(MicrophoneVolumeMenu.FromStep(off).Off, "The Off step was audible.");
    Assert(MicrophoneVolumeMenu.FromStep(-45).Decibels == -4.5d, "A step did not map to 0.1 dB.");
    Assert(!MicrophoneVolumeMenu.FromStep(min).Off, "The minimum step was off.");
    Assert(
      MicrophoneVolumeMenu.ToStep(MicrophoneVolumeMenu.FromStep(-123)) == -123,
      "Microphone volume steps did not round-trip."
    );
    Assert(MicrophoneVolumeMenu.FormatValue(off, korean: true) == "끔", "Korean Off text is wrong.");
    Assert(MicrophoneVolumeMenu.FormatValue(off, korean: false) == "Off", "English Off text is wrong.");
    Assert(MicrophoneVolumeMenu.FormatValue(0, korean: false) == "0 dB", "0 dB text is wrong.");
    Assert(MicrophoneVolumeMenu.FormatValue(50, korean: false) == "+5 dB", "Positive dB text is wrong.");
    Assert(MicrophoneVolumeMenu.FormatValue(-123, korean: false) == "-12.3 dB", "Fractional dB text is wrong.");
    Assert(
      MicrophoneVolumeMenu.Text(MicrophoneVolumeMenu.LabelKey, korean: true) == "TUFReplay 마이크",
      "Korean row label is wrong."
    );
    Assert(
      MicrophoneVolumeMenu.Text(MicrophoneVolumeMenu.DescriptionKey, korean: false) != null,
      "The row has no description."
    );
    Assert(
      MicrophoneVolumeMenu.Text("pauseMenu.settings.musicVolume", korean: false) == null,
      "ADOFAI's own setting text was replaced."
    );

    const string menu =
      "{\"general\":[{\"name\":\"language\",\"type\":\"Enum:Language\"}],"
      + "\"audio\":[{\"name\":\"volume\",\"type\":\"Int\",\"min\":0,\"max\":10},"
      + "{\"name\":\"interfaceVolume\",\"type\":\"Int\",\"min\":0,\"max\":10},"
      + "{\"name\":\"inputOffset\",\"type\":\"Int\"}]}";
    string withRow = MicrophoneVolumeMenu.AddRow(menu);
    JArray audio = (JArray)JObject.Parse(withRow)["audio"];
    Assert(audio.Count == 4, "The microphone volume row was not added once.");
    Assert(
      (string)audio[2]["name"] == MicrophoneVolumeMenu.RowName,
      "The microphone volume row is not after the interface volume."
    );
    Assert((int)audio[2]["min"] == off && (int)audio[2]["max"] == max, "The row range is wrong.");
    Assert(
      (int)audio[2]["changeBy"] == big && (int)audio[2]["changeBySmall"] == small,
      "The row does not use the 5 dB and 1 dB steps."
    );
    Assert((string)JObject.Parse(withRow)["general"][0]["name"] == "language", "Other tabs changed.");
    Assert(MicrophoneVolumeMenu.AddRow(withRow) == withRow, "The row was added twice.");
    Assert(MicrophoneVolumeMenu.AddRow("not json") == "not json", "Invalid menu JSON was changed.");
    const string noAudio = "{\"general\":[]}";
    Assert(MicrophoneVolumeMenu.AddRow(noAudio) == noAudio, "A menu without an audio tab was changed.");
    const string noInterface = "{\"audio\":[{\"name\":\"volume\",\"type\":\"Int\"}]}";
    JArray appended = (JArray)JObject.Parse(MicrophoneVolumeMenu.AddRow(noInterface))["audio"];
    Assert(
      (string)appended[1]["name"] == MicrophoneVolumeMenu.RowName,
      "The row was not appended without an interface volume."
    );

    string oldPath = Path.Combine(root, "volume-old-settings.json");
    File.WriteAllText(oldPath, "{\"Setting\":{\"MicrophoneVolumeDb\":20}}");
    TUFReplaySetting old = TUFReplaySetting.Load(oldPath);
    Assert(old.MicrophoneVolumeDb == 20d && !old.MicrophoneVolumeOff, "A volume saved by the companion was not kept.");

    string path = Path.Combine(root, "volume-settings.json");
    TUFReplaySettingStore.Initialize(path);
    MicrophoneVolume set = MicrophoneVolumeService.Set(MicrophoneVolumeMenu.FromStep(off));
    Assert(set.Off && MicrophoneVolumeService.Current.Off, "An Off microphone volume was not applied.");
    Assert(TUFReplaySetting.Load(path).MicrophoneVolumeOff, "An Off microphone volume was not persisted.");
    set = MicrophoneVolumeService.Set(MicrophoneVolume.Create(4.5, off: false));
    TUFReplaySetting persisted = TUFReplaySetting.Load(path);
    Assert(
      !persisted.MicrophoneVolumeOff && persisted.MicrophoneVolumeDb == 4.5d,
      "Microphone volume was not persisted."
    );
    Assert(!set.Off && set.Decibels == 4.5d, "Microphone volume did not return the saved value.");
  }

  private static void TestMicrophoneCalibrationState()
  {
    var state = new MicrophoneCalibrationState();
    state.BeginMeasurement("first");
    Assert(state.GetStatus().MicrophoneOffsetMs == 0, "The first calibration did not start from raw timing.");
    state.SetOffset(96);

    state.BeginMeasurement("second");
    MicrophoneCalibrationStatus second = state.GetStatus();
    Assert(second.OperationId == "second", "The second calibration operation was not started.");
    Assert(second.MicrophoneOffsetMs == 0, "The second calibration reused the previous correction.");
  }

  private static void TestCalibrationWaveforms(string root)
  {
    float[] inputs = CalibrationWaveformBuilder.FromInputEvents(
      new List<RecordedInput>
      {
        new RecordedInput(-50_000L, 1, RecordInputFlags.Down | RecordInputFlags.Async),
        new RecordedInput(250_000L, 1, RecordInputFlags.Down | RecordInputFlags.Async),
        new RecordedInput(260_000L, 1, RecordInputFlags.Async),
      },
      1000d
    );
    Assert(inputs[CalibrationWaveformBuilder.BinCount / 4] == 1f, "Input waveform missed a key-down timestamp.");
    Assert(inputs[0] == 0f, "Input waveform included a countdown key press.");
    Assert(CalibrationWaveformBuilder.HasSignal(inputs), "Input waveform signal detection failed.");
    Assert(
      !CalibrationWaveformBuilder.HasSignal(
        CalibrationWaveformBuilder.FromInputEvents(
          new List<RecordedInput> { new RecordedInput(250_000L, 1, RecordInputFlags.Async) },
          1000d
        )
      ),
      "Input waveform included a key-up timestamp."
    );

    string path = Path.Combine(root, "calibration-waveform.wav");
    using (var writer = new Pcm16WavWriter(path))
    {
      Assert(writer.TryEnqueue(new[] { 0.25f, -1f, 0.5f, 0f }, 4, 1), "Calibration WAV was not queued.");
      Assert(writer.Complete() == 4, "Calibration WAV frame count is incorrect.");
    }
    var recording = new CapturedMicrophoneRecording
    {
      RunId = "calibration",
      TempPath = path,
      SampleRate = 48000,
      Channels = 1,
      FrameCount = 4,
      CaptureStartOffsetUs = 500_000,
    };
    float[] microphone = CalibrationWaveformBuilder.FromPcm16(recording, 1000d);
    Assert(microphone.Length == CalibrationWaveformBuilder.BinCount, "Microphone waveform bin count is wrong.");
    Assert(
      microphone[CalibrationWaveformBuilder.BinCount / 2] > 0.99f,
      "Microphone waveform did not apply the capture start offset."
    );
    Assert(microphone[0] == 0f, "Microphone waveform leaked before its capture start.");

    float[] game = CalibrationWaveformBuilder.FromTimedPeaks(
      new[] { 0.5f, 1f },
      new long[] { 100, 600 },
      2,
      1000,
      1000d
    );
    Assert(game.Length == CalibrationWaveformBuilder.BinCount, "Game waveform bin count is wrong.");
    Assert(
      Math.Abs(game[CalibrationWaveformBuilder.BinCount / 20] - 0.5f) < 0.001f,
      "Game waveform peak normalization is wrong."
    );
    Assert(
      game[CalibrationWaveformBuilder.BinCount / 2] > 0.99f && game[CalibrationWaveformBuilder.BinCount * 4 / 5] == 0f,
      "Game waveform timing aggregation is wrong."
    );

    string referencePath = Path.Combine(root, "calibration-reference.waveform");
    using (var stream = new FileStream(referencePath, FileMode.Create, FileAccess.Write, FileShare.None))
    using (var writer = new BinaryWriter(stream))
    {
      writer.Write(System.Text.Encoding.ASCII.GetBytes("TUFWRF1\0"));
      writer.Write((uint)1000);
      writer.Write((uint)1);
      writer.Write((uint)4);
      writer.Write((ushort)0);
      writer.Write((ushort)32768);
      writer.Write(ushort.MaxValue);
      writer.Write((ushort)0);
    }
    CalibrationReferenceWaveform reference = CalibrationReferenceWaveform.Read(referencePath);
    float[] referenceSong = CalibrationWaveformBuilder.FromReferenceWaveform(reference, 1, 1000, 3d);
    Assert(referenceSong[0] > 0.49f, "Reference song waveform did not apply its source start frame.");
    Assert(referenceSong[CalibrationWaveformBuilder.BinCount / 3] > 0.99f, "Reference song waveform timing is wrong.");
    float[] scheduledSong = CalibrationWaveformBuilder.FromReferenceWaveform(reference, -1, 1000, 5d);
    Assert(scheduledSong[0] == 0f, "Scheduled song waveform did not preserve leading silence.");
    Assert(
      scheduledSong[CalibrationWaveformBuilder.BinCount * 2 / 5] > 0.49f
        && scheduledSong[CalibrationWaveformBuilder.BinCount * 3 / 5] > 0.99f,
      "Scheduled song waveform did not shift source peaks onto the gameplay timeline."
    );
    Assert(
      CalibrationWaveformBuilder.SourceFrameAtDspTime(9.5d, 8d, true, 0.5d, 4d, 1d, 1000) == -500,
      "Scheduled calibration audio did not preserve its leading silence."
    );
    Assert(
      CalibrationWaveformBuilder.SourceFrameAtDspTime(10d, 8d, true, 0.5d, 4d, 1d, 1000) == 0,
      "Scheduled calibration audio did not start at source frame zero."
    );
    Assert(
      CalibrationWaveformBuilder.SourceFrameAtDspTime(10d, 8d, false, 0.5d, 4d, 2d, 1000) == 4000,
      "Pitched source frame calculation is wrong."
    );
  }

  private sealed class ThreadTrackingMemoryStream : MemoryStream
  {
    private int _readThreadId;

    public ThreadTrackingMemoryStream(byte[] buffer)
      : base(buffer) { }

    public int ReadThreadId => System.Threading.Volatile.Read(ref _readThreadId);

    public override int Read(byte[] buffer, int offset, int count)
    {
      System.Threading.Volatile.Write(ref _readThreadId, System.Threading.Thread.CurrentThread.ManagedThreadId);
      return base.Read(buffer, offset, count);
    }
  }

  private sealed class ControlledReadStream : MemoryStream
  {
    private readonly int _maximumReadBytes;
    private readonly System.Threading.ManualResetEventSlim _allowBlockedReads = new(false);
    private int _readCount;

    public ControlledReadStream(byte[] buffer, int maximumReadBytes)
      : base(buffer)
    {
      _maximumReadBytes = maximumReadBytes;
    }

    public void AllowBlockedReads() => _allowBlockedReads.Set();

    public override int Read(byte[] buffer, int offset, int count)
    {
      if (System.Threading.Interlocked.Increment(ref _readCount) > 1)
        _allowBlockedReads.Wait(1000);
      return base.Read(buffer, offset, Math.Min(count, _maximumReadBytes));
    }

    protected override void Dispose(bool disposing)
    {
      _allowBlockedReads.Set();
      _allowBlockedReads.Dispose();
      base.Dispose(disposing);
    }
  }

  private static StoredMicrophoneRecording PlaybackRecording(
    string path,
    long frameCount,
    int sampleRate = 48000,
    int channels = 1
  )
  {
    return new StoredMicrophoneRecording
    {
      RunId = "test-run",
      FilePath = path,
      Format = "wav/pcm16",
      SampleRate = sampleRate,
      Channels = channels,
      FrameCount = frameCount,
      CaptureStartOffsetUs = 0L,
      ByteLength = new FileInfo(path).Length,
    };
  }

  private static void WriteTestPcm16Wave(string path, int sampleRate, short channels, short[] samples)
  {
    using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
    using var writer = new BinaryWriter(stream);
    int dataLength = samples.Length * 2;
    writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
    writer.Write(36 + dataLength);
    writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
    writer.Write(16);
    writer.Write((short)1);
    writer.Write(channels);
    writer.Write(sampleRate);
    writer.Write(sampleRate * channels * 2);
    writer.Write((short)(channels * 2));
    writer.Write((short)16);
    writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
    writer.Write(dataLength);
    foreach (short sample in samples)
      writer.Write(sample);
  }
}
