using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using TUFReplay.Recording.Input;
using TUFReplay.Replay.Models;
using TUFReplay.Replay.NativeInput;
using TUFReplay.Shared.Database;
using TUFReplay.Shared.NativeInput;
using static TestFixture;

// Linux input: evdev decoding and key mapping run everywhere; the uinput -> evdev round trip
// runs on Linux and needs read access to /dev/input (input group) and write access to
// /dev/uinput.
internal static class LinuxNativeInputSuite
{
  private const int KeyA = 30;
  private const int KeyS = 31;
  private const int KeyD = 32;
  private const int KeySpace = 57;
  private static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(2);

  internal static void RunAll(bool requireDevices = false)
  {
    DecoderReportsKeysRepeatsAndUnmappedCodes();
    DecoderIgnoresEventsUntilReportAfterDrop();
    LinuxCodesNameUnityKeys();
    PlatformConversionReachesLinuxAndBack();
    ReplayDeviceSkipsSystemKeys();
    if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
    {
      Console.WriteLine("TUFReplay Linux input mapping tests passed (device tests need Linux).");
      return;
    }
    if (!LinuxUinputDevice.TryCreate("TUFReplay test input", out LinuxUinputDevice device, out string failure))
    {
      if (requireDevices)
        throw new InvalidOperationException(
          "The uinput device could not be created: " + failure + ". Give the input group access to /dev/uinput."
        );
      Console.WriteLine("TUFReplay Linux input device tests skipped: " + failure);
      return;
    }
    using (device)
      RunDeviceRoundTrip(device);
    SystemSqliteLoads();
    Console.WriteLine("TUFReplay Linux input tests passed.");
  }

  private static void DecoderReportsKeysRepeatsAndUnmappedCodes()
  {
    var sink = new RecordingSink();
    byte[] buffer = Events(
      (5, 250_000, LinuxEvdev.TypeKey, KeyA, 1),
      (5, 250_000, LinuxEvdev.TypeSync, LinuxEvdev.SyncReport, 0),
      (5, 300_000, LinuxEvdev.TypeKey, KeyA, 2),
      (5, 300_000, LinuxEvdev.TypeKey, 0x14A, 1),
      (5, 300_000, LinuxEvdev.TypeRelative, LinuxEvdev.RelativeX, 3),
      (5, 400_000, LinuxEvdev.TypeKey, LinuxNativeInputKey.MouseLeft, 1),
      (5, 500_000, LinuxEvdev.TypeKey, KeyA, 0)
    );
    new LinuxEvdevKeyDecoder().Decode(buffer, buffer.Length, sink);
    Assert(sink.Keys.Count == 3, "evdev decoding did not report exactly the press, click and release.");
    Assert(
      sink.Keys[0] == (KeyA, true, 5_250_000_000L) && sink.Keys[2] == (KeyA, false, 5_500_000_000L),
      "evdev decoding lost the key or its kernel timestamp."
    );
    Assert(sink.Keys[1].Code == LinuxNativeInputKey.MouseLeft, "evdev decoding dropped the mouse button.");
    Assert(sink.Repeats == 1 && sink.Unmapped == 1 && sink.Dropped == 0, "evdev decoding miscounted diagnostics.");
  }

  private static void DecoderIgnoresEventsUntilReportAfterDrop()
  {
    var sink = new RecordingSink();
    var decoder = new LinuxEvdevKeyDecoder();
    byte[] first = Events(
      (1, 0, LinuxEvdev.TypeKey, KeyA, 1),
      (1, 0, LinuxEvdev.TypeSync, LinuxEvdev.SyncDropped, 0),
      (1, 10, LinuxEvdev.TypeKey, KeyS, 1)
    );
    // The drop spans two reads: the second read still belongs to the dropped packet.
    byte[] second = Events(
      (1, 20, LinuxEvdev.TypeKey, KeyD, 1),
      (1, 20, LinuxEvdev.TypeSync, LinuxEvdev.SyncReport, 0),
      (1, 30, LinuxEvdev.TypeKey, KeyA, 0)
    );
    decoder.Decode(first, first.Length, sink);
    decoder.Decode(second, second.Length, sink);
    Assert(sink.Dropped == 1, "SYN_DROPPED was not reported as lost input.");
    Assert(
      sink.Keys.Count == 2 && sink.Keys[0].Code == KeyA && sink.Keys[0].Down && !sink.Keys[1].Down,
      "Events between SYN_DROPPED and SYN_REPORT were not ignored."
    );
  }

  private static void LinuxCodesNameUnityKeys()
  {
    (int Code, string Name)[] expected =
    {
      (KeyA, "A"),
      (KeySpace, "Space"),
      (28, "Return"),
      (96, "KeypadEnter"),
      (100, "RightAlt"),
      (122, "RightAlt"),
      (123, "RightControl"),
      (125, "LeftWindows"),
      (127, "Menu"),
      (183, "F13"),
      (LinuxNativeInputKey.MouseRight, "Mouse1"),
    };
    foreach ((int code, string name) in expected)
    {
      Assert(
        NativeInputKeyCodeMapper.TryGetUnityKeyName("linux", new RecordedInput(0, code, 0), out string actual)
          && actual == name,
        "Linux key " + code + " did not name Unity key " + name + "."
      );
    }
    Assert(NativeInputKeyCodeMapper.IsSupportedSourcePlatform("linux"), "Linux recordings were not supported.");
    foreach (LogicalKeyboardKey label in Enum.GetValues(typeof(LogicalKeyboardKey)))
    {
      if (!NativeInputKeyCodeMapper.TryConvertLogicalKey("linux", label, out int code))
        continue;
      var input = new RecordedInput(0, code, RecordInputFlags.Down);
      List<RecordedInput> back = NativeInputKeyCodeMapper.ConvertNativePlatform(
        new List<RecordedInput> { input },
        "linux",
        "linux",
        out int dropped
      );
      Assert(dropped == 0 && back[0].Key == code, "Linux key " + label + " did not round trip.");
    }
  }

  private static void PlatformConversionReachesLinuxAndBack()
  {
    var windows = new List<RecordedInput>
    {
      new RecordedInput(10, 0x41, RecordInputFlags.Down | RecordInputFlags.Async),
      new RecordedInput(20, 0x0D, RecordInputFlags.Down | RecordInputFlags.ExtendedKey),
      new RecordedInput(30, 0x15, RecordInputFlags.Down, 0x38, 0x01),
    };
    List<RecordedInput> linux = NativeInputKeyCodeMapper.ConvertNativePlatform(
      windows,
      "windows",
      "linux",
      out int dropped
    );
    Assert(
      dropped == 0 && linux[0].Key == KeyA && linux[1].Key == 96 && linux[2].Key == 100,
      "Windows keys did not convert to Linux evdev codes."
    );
    Assert(
      linux[0].TimeUs == 10 && linux[0].Async && !linux[1].ExtendedKey,
      "Converting to Linux lost the time or flags, or kept the Windows extended flag."
    );

    var mac = new List<RecordedInput>
    {
      new RecordedInput(0, 0x31, RecordInputFlags.Down),
      new RecordedInput(1, 128, 0),
    };
    linux = NativeInputKeyCodeMapper.ConvertNativePlatform(mac, "macos", "linux", out dropped);
    Assert(
      dropped == 0 && linux[0].Key == KeySpace && linux[1].Key == LinuxNativeInputKey.MouseLeft,
      "macOS keys did not convert to Linux."
    );

    var fromLinux = new List<RecordedInput>
    {
      new RecordedInput(0, 97, RecordInputFlags.Down),
      new RecordedInput(1, 122, RecordInputFlags.Down),
      new RecordedInput(2, 0x2FE, RecordInputFlags.Down),
    };
    List<RecordedInput> win = NativeInputKeyCodeMapper.ConvertNativePlatform(
      fromLinux,
      "linux",
      "windows",
      out dropped
    );
    Assert(
      dropped == 1 && win.Count == 2 && win[0].Key == 0xA3 && win[0].ExtendedKey && win[1].Key == 0xA5,
      "Linux keys did not convert to Windows, or an unnamed key was kept."
    );
    List<RecordedInput> macOut = NativeInputKeyCodeMapper.ConvertNativePlatform(
      fromLinux,
      "linux",
      "macos",
      out dropped
    );
    Assert(dropped == 1 && macOut[0].Key == 0x3E, "Linux keys did not convert to macOS.");
  }

  private static void ReplayDeviceSkipsSystemKeys()
  {
    Assert(LinuxUinputDevice.IsEmittable(KeyA), "The replay device could not press A.");
    Assert(LinuxUinputDevice.IsEmittable(122), "The replay device could not press the Hangul key.");
    Assert(LinuxUinputDevice.IsEmittable(LinuxNativeInputKey.MouseExtra), "The replay device could not click.");
    Assert(!LinuxUinputDevice.IsEmittable(LinuxNativeInputKey.Escape), "The replay device could press Escape.");
    Assert(!LinuxUinputDevice.IsEmittable(116), "The replay device could press Power.");
    Assert(!LinuxUinputDevice.IsEmittable(115), "The replay device could press Volume Up.");
  }

  private static void RunDeviceRoundTrip(LinuxUinputDevice device)
  {
    Assert(device.WaitUntilReadable(EventTimeout), "The uinput event node never became readable.");
    var received = new ConcurrentQueue<NativeInputTransition>();
    var source = new LinuxEvdevInputEventSource("TUFReplay test ignored");
    source.Start(received.Enqueue);
    try
    {
      Assert(source.IsRunning && source.DeviceCount > 0, "The evdev source did not open any device.");
      var emitter = new LinuxUinputNativeInputEmitter(device);

      long before = Stopwatch.GetTimestamp();
      Emit(emitter, (KeyA, true), (KeyA, false), (KeySpace, true), (KeySpace, false));
      long after = Stopwatch.GetTimestamp();
      List<NativeInputTransition> keys = Take(received, 4);
      Assert(
        keys.Select(k => (k.Key, k.Down))
          .SequenceEqual(new[] { (KeyA, true), (KeyA, false), (KeySpace, true), (KeySpace, false) }),
        "Replayed keys did not come back through evdev in order."
      );
      long slack = Stopwatch.Frequency / 1000;
      Assert(
        keys.All(k => k.CaptureTimestampTicks >= before - slack && k.CaptureTimestampTicks <= after + slack),
        "evdev timestamps did not land on the Stopwatch timeline. before="
          + before
          + " after="
          + after
          + " got="
          + string.Join(",", keys.Select(k => k.CaptureTimestampTicks))
      );

      Emit(emitter, (KeyA, true));
      Take(received, 1);
      source.RefreshPhysicalState();
      Assert(source.TryGetPhysicalKeyState(KeyA, out bool down) && down, "The key state did not show A held.");
      Emit(emitter, (KeyA, false));
      Take(received, 1);
      source.RefreshPhysicalState();
      Assert(source.TryGetPhysicalKeyState(KeyA, out down) && !down, "The key state still showed A held.");

      Emit(emitter, (LinuxNativeInputKey.MouseLeft, true), (LinuxNativeInputKey.MouseLeft, false));
      Assert(
        Take(received, 2).All(k => k.Key == LinuxNativeInputKey.MouseLeft),
        "The mouse button did not come back through evdev."
      );

      Assert(!emitter.IsSupported(LinuxNativeInputKey.Escape), "The emitter accepted Escape.");
      NativeInputEmitResult escape = emitter.EmitBatch(
        new[] { new NativeInputEmission(LinuxNativeInputKey.Escape, true) },
        0,
        1
      );
      Assert(escape.Emitted == 0, "The emitter pressed Escape.");

      int devices = source.DeviceCount;
      AssertIgnoredDeviceIsSkipped(source, received, devices);
      AssertHotplug(source, received, devices);
      Assert(source.GetDiagnostics().Callbacks >= 8, "The evdev source did not count its callbacks.");
      Assert(source.ConsumeDroppedEvents() == 0, "The evdev source reported lost events.");
    }
    finally
    {
      source.Stop();
    }
    Assert(!source.IsRunning && source.DeviceCount == 0, "The evdev source kept running after Stop.");
  }

  private static void AssertIgnoredDeviceIsSkipped(
    LinuxEvdevInputEventSource source,
    ConcurrentQueue<NativeInputTransition> received,
    int devices
  )
  {
    Assert(
      LinuxUinputDevice.TryCreate("TUFReplay test ignored", out LinuxUinputDevice ignored, out string failure),
      "The ignored test device could not be created: " + failure
    );
    using (ignored)
    {
      Assert(ignored.WaitUntilReadable(EventTimeout), "The ignored device never became readable.");
      Thread.Sleep(200);
      Emit(new LinuxUinputNativeInputEmitter(ignored), (KeyS, true), (KeyS, false));
      Thread.Sleep(200);
      Assert(source.DeviceCount == devices && received.IsEmpty, "Capture read the device it should skip.");
    }
  }

  private static void AssertHotplug(
    LinuxEvdevInputEventSource source,
    ConcurrentQueue<NativeInputTransition> received,
    int devices
  )
  {
    Assert(
      LinuxUinputDevice.TryCreate("TUFReplay test hotplug", out LinuxUinputDevice plugged, out string failure),
      "The hotplug test device could not be created: " + failure
    );
    using (plugged)
    {
      WaitFor(() => source.DeviceCount == devices + 1, "Capture did not open a device plugged in later.");
      Emit(new LinuxUinputNativeInputEmitter(plugged), (KeyD, true), (KeyD, false));
      Assert(Take(received, 2).All(k => k.Key == KeyD), "Keys from the plugged device did not arrive.");
    }
    WaitFor(() => source.DeviceCount == devices, "Capture kept a device that was unplugged.");
    Assert(source.IsRunning, "Unplugging a device stopped capture.");
  }

  private static void SystemSqliteLoads()
  {
    Assert(
      string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TUFREPLAY_SQLITE_NATIVE_LIBRARY")),
      "The system SQLite test must run without TUFREPLAY_SQLITE_NATIVE_LIBRARY."
    );
    NativeSqliteLoader.Initialize();
    using var connection = new SqliteConnection("Data Source=:memory:");
    connection.Open();
    using SqliteCommand command = connection.CreateCommand();
    command.CommandText = "select sqlite_version()";
    Assert(command.ExecuteScalar() is string version && version.Length > 0, "The system SQLite did not answer.");
  }

  private static void Emit(INativeInputEmitter emitter, params (int Code, bool Down)[] keys)
  {
    NativeInputEmission[] emissions = keys.Select(k => new NativeInputEmission(k.Code, k.Down)).ToArray();
    NativeInputEmitResult result = emitter.EmitBatch(emissions, 0, emissions.Length);
    Assert(result.Complete(emissions.Length), "uinput write failed. error=" + result.NativeError);
  }

  private static List<NativeInputTransition> Take(ConcurrentQueue<NativeInputTransition> queue, int count)
  {
    var taken = new List<NativeInputTransition>(count);
    Stopwatch elapsed = Stopwatch.StartNew();
    while (taken.Count < count)
    {
      if (queue.TryDequeue(out NativeInputTransition transition))
      {
        taken.Add(transition);
        continue;
      }
      Assert(elapsed.Elapsed < EventTimeout, "Only " + taken.Count + " of " + count + " key events arrived.");
      Thread.Sleep(1);
    }
    return taken;
  }

  private static void WaitFor(Func<bool> condition, string message)
  {
    Stopwatch elapsed = Stopwatch.StartNew();
    while (!condition())
    {
      Assert(elapsed.Elapsed < EventTimeout, message);
      Thread.Sleep(5);
    }
  }

  private static byte[] Events(params (long Seconds, long Microseconds, ushort Type, int Code, int Value)[] events)
  {
    byte[] buffer = new byte[events.Length * LinuxEvdev.EventSize];
    for (int i = 0; i < events.Length; i++)
    {
      int offset = i * LinuxEvdev.EventSize;
      LinuxEvdev.WriteEvent(buffer, offset, events[i].Type, (ushort)events[i].Code, events[i].Value);
      BitConverter.GetBytes(events[i].Seconds).CopyTo(buffer, offset);
      BitConverter.GetBytes(events[i].Microseconds).CopyTo(buffer, offset + 8);
    }
    return buffer;
  }

  private sealed class RecordingSink : ILinuxEvdevKeySink
  {
    public readonly List<(int Code, bool Down, long TimestampNs)> Keys = new List<(int, bool, long)>();
    public int Repeats;
    public int Unmapped;
    public int Dropped;

    public void OnKey(int code, bool down, long timestampNs) => Keys.Add((code, down, timestampNs));

    public void OnRepeat() => Repeats++;

    public void OnUnmapped() => Unmapped++;

    public void OnDropped() => Dropped++;
  }
}
