using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using TUFReplay.Shared.Native;
using TUFReplay.Shared.NativeInput;

namespace TUFReplay.Recording.Input;

// Reads key transitions from /dev/input/event* like SkyHook does on Linux, so it needs the
// same access (the input group). The kernel stamps every event, so a late reader thread never
// moves a recorded time. Devices plugged in later arrive through inotify, and a device that
// disappears is dropped without stopping capture.
internal sealed unsafe class LinuxEvdevInputEventSource : INativeInputEventSource, ILinuxEvdevKeySink
{
  private const string InputDirectory = "/dev/input";
  private const string EventNodePrefix = "event";
  private const int ReadBatchEvents = 64;
  private const int InotifyHeaderSize = 16;
  private const uint InotifyOverflow = 0x4000;
  private const uint InotifyMask =
    LinuxLibc.InotifyCreate | LinuxLibc.InotifyAttrib | LinuxLibc.InotifyDelete | LinuxLibc.InotifyMovedTo;
  private static readonly int[] RecordedKeyCodes = CreateRecordedKeyCodes();
  private static readonly ulong GetTypeBits = LinuxEvdev.GetBits(0, LinuxEvdev.TypeBitsLength);
  private static readonly ulong GetKeyBits = LinuxEvdev.GetBits(LinuxEvdev.TypeKey, LinuxEvdev.KeyBitsLength);
  private static readonly ulong GetKeyState = LinuxEvdev.GetKeyState(LinuxEvdev.KeyBitsLength);
  private static readonly ulong GetName = LinuxEvdev.GetName(LinuxEvdev.NameLength);

  private readonly object _gate = new object();
  private readonly string _ignoredDeviceName;
  private readonly Dictionary<string, Device> _devices = new Dictionary<string, Device>(StringComparer.Ordinal);
  private readonly HashSet<string> _ignoredPaths = new HashSet<string>(StringComparer.Ordinal);
  private readonly byte[] _readBuffer = new byte[ReadBatchEvents * LinuxEvdev.EventSize];
  private readonly byte[] _inotifyBuffer = new byte[4096];
  private readonly byte[] _typeBits = new byte[LinuxEvdev.TypeBitsLength];
  private readonly byte[] _keyBits = new byte[LinuxEvdev.KeyBitsLength];
  private readonly byte[] _nameBuffer = new byte[LinuxEvdev.NameLength];
  private readonly byte[] _snapshot = new byte[LinuxNativeInputKey.Capacity];
  private LinuxLibc.PollFd[] _pollFds = new LinuxLibc.PollFd[16];
  private Device[] _pollDevices = new Device[16];
  private int _pollCount;
  private bool _devicesChanged;
  private Action<NativeInputTransition> _onTransition;
  private Thread _worker;
  private int _wakeFd = -1;
  private int _inotifyFd = -1;
  private long _originNs;
  private long _originTicks;
  private volatile bool _running;
  private volatile bool _stopping;
  private Exception _workerFailure;
  private long _callbacks;
  private long _repeats;
  private long _unmapped;
  private long _dropped;

  private sealed class Device
  {
    public readonly string Path;
    public readonly int Fd;
    public readonly LinuxEvdevKeyDecoder Decoder = new LinuxEvdevKeyDecoder();

    public Device(string path, int fd)
    {
      Path = path;
      Fd = fd;
    }
  }

  private enum OpenResult
  {
    Opened,
    Ignored,
    Denied,
    Failed,
  }

  public LinuxEvdevInputEventSource()
    : this(LinuxUinputDevice.DeviceName) { }

  // Tests read TUFReplay's own replay device; capture skips it.
  internal LinuxEvdevInputEventSource(string ignoredDeviceName)
  {
    _ignoredDeviceName = ignoredDeviceName;
  }

  public string Name => "linux-evdev-v1";
  public bool UsesExtendedKeyState => false;
  public IReadOnlyList<int> SnapshotKeyCodes => RecordedKeyCodes;

  public bool IsRunning
  {
    get
    {
      lock (_gate)
        return _running && _workerFailure == null && _worker != null;
    }
  }

  internal int DeviceCount
  {
    get
    {
      lock (_gate)
        return _devices.Count;
    }
  }

  public void Start(Action<NativeInputTransition> onTransition)
  {
    if (onTransition == null)
      throw new ArgumentNullException(nameof(onTransition));
    lock (_gate)
    {
      if (_worker != null)
        return;
      if (!LinuxLibc.IsSupportedProcess)
        throw new PlatformNotSupportedException("linux_evdev_requires_x86_64_linux");
      try
      {
        // EFD_* and IN_* share O_NONBLOCK/O_CLOEXEC's values.
        _wakeFd = LinuxLibc.EventFd(0, LinuxLibc.OpenNonBlocking | LinuxLibc.OpenCloseOnExec);
        if (_wakeFd < 0)
          throw ErrnoException("eventfd");
        _inotifyFd = LinuxLibc.InotifyInit(LinuxLibc.OpenNonBlocking | LinuxLibc.OpenCloseOnExec);
        if (_inotifyFd < 0)
          throw ErrnoException("inotify_init1");
        if (LinuxLibc.InotifyAddWatch(_inotifyFd, InputDirectory, InotifyMask) < 0)
          throw ErrnoException("inotify_add_watch(" + InputDirectory + ")");
        CaptureClockOrigin();
        int denied = ScanDevicesLocked();
        if (_devices.Count == 0 && denied > 0)
          throw new UnauthorizedAccessException("linux_input_permission_denied");
        _onTransition = onTransition;
        _workerFailure = null;
        _stopping = false;
        Interlocked.Exchange(ref _dropped, 0);
        RefreshPhysicalStateLocked();
        _running = true;
        _worker = new Thread(RunWorker) { IsBackground = true, Name = "TUFReplay evdev reader" };
        _worker.Start();
      }
      catch
      {
        _running = false;
        CloseAllLocked();
        throw;
      }
    }
  }

  public void Stop()
  {
    Thread worker;
    lock (_gate)
    {
      _stopping = true;
      _running = false;
      worker = _worker;
      if (_wakeFd >= 0)
      {
        ulong one = 1;
        LinuxLibc.Write(_wakeFd, &one, (UIntPtr)sizeof(ulong));
      }
    }
    // The worker takes the gate to add or drop devices, so join outside it.
    if (worker != null && Thread.CurrentThread != worker)
      worker.Join();
    lock (_gate)
    {
      _worker = null;
      CloseAllLocked();
      _onTransition = null;
      Array.Clear(_snapshot, 0, _snapshot.Length);
    }
  }

  public void RefreshPhysicalState()
  {
    lock (_gate)
      RefreshPhysicalStateLocked();
  }

  public bool TryGetPhysicalKeyState(int keyCode, out bool isDown)
  {
    lock (_gate)
    {
      bool known = keyCode >= 0 && keyCode < _snapshot.Length;
      isDown = known && _snapshot[keyCode] != 0;
      return known;
    }
  }

  public long ConsumeDroppedEvents() => Interlocked.Exchange(ref _dropped, 0);

  public NativeInputSourceDiagnostics GetDiagnostics()
  {
    int devices;
    lock (_gate)
      devices = _devices.Count;
    return new NativeInputSourceDiagnostics(
      Interlocked.Read(ref _callbacks),
      Interlocked.Read(ref _repeats),
      Interlocked.Read(ref _unmapped),
      devices,
      0
    );
  }

  internal long ToStopwatchTicks(long timestampNs) =>
    _originTicks + (long)Math.Round((timestampNs - _originNs) * (double)Stopwatch.Frequency / 1_000_000_000d);

  void ILinuxEvdevKeySink.OnKey(int code, bool down, long timestampNs)
  {
    Interlocked.Increment(ref _callbacks);
    try
    {
      _onTransition?.Invoke(
        new NativeInputTransition(ToStopwatchTicks(timestampNs), timestampNs, code, down, false, code)
      );
    }
    catch
    {
      Interlocked.Increment(ref _dropped);
    }
  }

  void ILinuxEvdevKeySink.OnRepeat() => Interlocked.Increment(ref _repeats);

  void ILinuxEvdevKeySink.OnUnmapped() => Interlocked.Increment(ref _unmapped);

  void ILinuxEvdevKeySink.OnDropped() => Interlocked.Increment(ref _dropped);

  private void RunWorker()
  {
    try
    {
      while (!_stopping)
      {
        int count = PreparePollSet();
        int ready;
        fixed (LinuxLibc.PollFd* fds = _pollFds)
          ready = LinuxLibc.Poll(fds, (ulong)count, -1);
        if (ready < 0)
        {
          int error = Marshal.GetLastWin32Error();
          // Mono's GC suspends threads with signals, which interrupt poll.
          if (error == LinuxLibc.ErrorInterrupted)
            continue;
          throw new InvalidOperationException("poll failed. errno=" + error);
        }
        if (_stopping)
          break;
        for (int i = 2; i < count; i++)
        {
          if (_pollFds[i].Revents != 0)
            ReadDevice(_pollDevices[i - 2]);
        }
        if (_pollFds[1].Revents != 0)
          ReadInotify();
      }
    }
    catch (Exception exception)
    {
      _workerFailure = exception;
      _running = false;
    }
  }

  private int PreparePollSet()
  {
    lock (_gate)
    {
      if (_devicesChanged)
      {
        int count = 2 + _devices.Count;
        if (_pollFds.Length < count)
        {
          _pollFds = new LinuxLibc.PollFd[count * 2];
          _pollDevices = new Device[count * 2];
        }
        _pollFds[0] = new LinuxLibc.PollFd { Fd = _wakeFd, Events = LinuxLibc.PollIn };
        _pollFds[1] = new LinuxLibc.PollFd { Fd = _inotifyFd, Events = LinuxLibc.PollIn };
        int index = 2;
        foreach (Device device in _devices.Values)
        {
          _pollFds[index] = new LinuxLibc.PollFd { Fd = device.Fd, Events = LinuxLibc.PollIn };
          _pollDevices[index - 2] = device;
          index++;
        }
        Array.Clear(_pollDevices, index - 2, _pollDevices.Length - (index - 2));
        _pollCount = count;
        _devicesChanged = false;
      }
      for (int i = 0; i < _pollCount; i++)
        _pollFds[i].Revents = 0;
      return _pollCount;
    }
  }

  private void ReadDevice(Device device)
  {
    while (true)
    {
      long read;
      fixed (byte* buffer = _readBuffer)
        read = (long)LinuxLibc.Read(device.Fd, buffer, (UIntPtr)_readBuffer.Length);
      if (read > 0)
      {
        device.Decoder.Decode(_readBuffer, (int)read, this);
        if (read < _readBuffer.Length)
          return;
        continue;
      }
      int error = read < 0 ? Marshal.GetLastWin32Error() : 0;
      if (error == LinuxLibc.ErrorAgain)
        return;
      if (error == LinuxLibc.ErrorInterrupted)
        continue;
      // ENODEV after an unplug, or EOF: keep capturing from the other devices.
      RemoveDevice(device);
      return;
    }
  }

  private void ReadInotify()
  {
    bool rescan = false;
    while (true)
    {
      long read;
      fixed (byte* buffer = _inotifyBuffer)
        read = (long)LinuxLibc.Read(_inotifyFd, buffer, (UIntPtr)_inotifyBuffer.Length);
      if (read <= 0)
      {
        int error = read < 0 ? Marshal.GetLastWin32Error() : 0;
        if (error == LinuxLibc.ErrorInterrupted)
          continue;
        if (error == LinuxLibc.ErrorAgain)
          break;
        throw new InvalidOperationException("inotify read failed. errno=" + error);
      }
      int offset = 0;
      while (offset + InotifyHeaderSize <= read)
      {
        uint mask = BitConverter.ToUInt32(_inotifyBuffer, offset + 4);
        int nameLength = (int)BitConverter.ToUInt32(_inotifyBuffer, offset + 12);
        string name = ReadInotifyName(offset + InotifyHeaderSize, nameLength);
        offset += InotifyHeaderSize + nameLength;
        if ((mask & InotifyOverflow) != 0)
        {
          rescan = true;
          continue;
        }
        if (name == null || !name.StartsWith(EventNodePrefix, StringComparison.Ordinal))
          continue;
        string path = InputDirectory + "/" + name;
        lock (_gate)
        {
          // A new device may reuse the node name of an ignored one.
          if ((mask & LinuxLibc.InotifyDelete) != 0)
            _ignoredPaths.Remove(path);
          else
            TryOpenDeviceLocked(path);
        }
      }
    }
    if (!rescan)
      return;
    lock (_gate)
    {
      _ignoredPaths.Clear();
      ScanDevicesLocked();
    }
  }

  private string ReadInotifyName(int offset, int length)
  {
    int end = offset;
    int limit = Math.Min(offset + length, _inotifyBuffer.Length);
    while (end < limit && _inotifyBuffer[end] != 0)
      end++;
    return end == offset ? null : Encoding.ASCII.GetString(_inotifyBuffer, offset, end - offset);
  }

  // Returns how many event nodes could not be opened for lack of permission.
  private int ScanDevicesLocked()
  {
    string[] paths;
    try
    {
      paths = Directory.GetFiles(InputDirectory, EventNodePrefix + "*");
    }
    catch (IOException)
    {
      return 0;
    }
    catch (UnauthorizedAccessException)
    {
      return 1;
    }
    int denied = 0;
    foreach (string path in paths)
    {
      if (TryOpenDeviceLocked(path) == OpenResult.Denied)
        denied++;
    }
    return denied;
  }

  private OpenResult TryOpenDeviceLocked(string path)
  {
    if (_devices.ContainsKey(path) || _ignoredPaths.Contains(path))
      return OpenResult.Ignored;
    int fd = LinuxLibc.Open(path, LinuxLibc.OpenReadOnly | LinuxLibc.OpenNonBlocking | LinuxLibc.OpenCloseOnExec);
    if (fd < 0)
    {
      // udev may not have given the input group access yet; IN_ATTRIB retries it.
      int error = Marshal.GetLastWin32Error();
      return error == LinuxLibc.ErrorAccess || error == LinuxLibc.ErrorPermission
        ? OpenResult.Denied
        : OpenResult.Failed;
    }
    if (!IsRecordedDeviceLocked(fd) || !UseMonotonicClock(fd))
    {
      LinuxLibc.Close(fd);
      _ignoredPaths.Add(path);
      return OpenResult.Ignored;
    }
    _devices[path] = new Device(path, fd);
    _devicesChanged = true;
    return OpenResult.Opened;
  }

  private bool IsRecordedDeviceLocked(int fd)
  {
    fixed (byte* typeBits = _typeBits)
    {
      if (LinuxLibc.Ioctl(fd, GetTypeBits, typeBits) < 0)
        return false;
    }
    if (!LinuxEvdev.TestBit(_typeBits, LinuxEvdev.TypeKey))
      return false;
    Array.Clear(_keyBits, 0, _keyBits.Length);
    fixed (byte* keyBits = _keyBits)
    {
      if (LinuxLibc.Ioctl(fd, GetKeyBits, keyBits) < 0)
        return false;
    }
    bool hasRecordedKey = false;
    foreach (int code in RecordedKeyCodes)
    {
      if (LinuxEvdev.TestBit(_keyBits, code))
      {
        hasRecordedKey = true;
        break;
      }
    }
    return hasRecordedKey && !IsIgnoredDeviceNameLocked(fd);
  }

  private bool IsIgnoredDeviceNameLocked(int fd)
  {
    if (_ignoredDeviceName == null)
      return false;
    Array.Clear(_nameBuffer, 0, _nameBuffer.Length);
    int length;
    fixed (byte* buffer = _nameBuffer)
      length = LinuxLibc.Ioctl(fd, GetName, buffer);
    if (length <= 0)
      return false;
    int end = Array.IndexOf(_nameBuffer, (byte)0, 0, Math.Min(length, _nameBuffer.Length));
    string name = Encoding.ASCII.GetString(_nameBuffer, 0, end < 0 ? Math.Min(length, _nameBuffer.Length) : end);
    return string.Equals(name, _ignoredDeviceName, StringComparison.Ordinal);
  }

  // Event times otherwise use CLOCK_REALTIME, which jumps when the wall clock is set.
  private static bool UseMonotonicClock(int fd)
  {
    int clock = LinuxLibc.ClockMonotonic;
    return LinuxLibc.Ioctl(fd, LinuxEvdev.SetClockId, &clock) == 0;
  }

  private void RemoveDevice(Device device)
  {
    lock (_gate)
    {
      if (!_devices.TryGetValue(device.Path, out Device current) || !ReferenceEquals(current, device))
        return;
      _devices.Remove(device.Path);
      LinuxLibc.Close(device.Fd);
      _devicesChanged = true;
    }
  }

  private void RefreshPhysicalStateLocked()
  {
    Array.Clear(_snapshot, 0, _snapshot.Length);
    foreach (Device device in _devices.Values)
    {
      int result;
      fixed (byte* keyBits = _keyBits)
        result = LinuxLibc.Ioctl(device.Fd, GetKeyState, keyBits);
      // A device that just disappeared fails here; the worker drops it.
      if (result < 0)
        continue;
      foreach (int code in RecordedKeyCodes)
      {
        if (LinuxEvdev.TestBit(_keyBits, code))
          _snapshot[code] = 1;
      }
    }
  }

  // The first libc call loads the library and builds its stub, about 200 us, which would put
  // every recorded time half of that early. Pair the clocks after it, keeping the tightest pair.
  private void CaptureClockOrigin()
  {
    LinuxLibc.MonotonicNowNs();
    long tightest = long.MaxValue;
    for (int i = 0; i < 8; i++)
    {
      long before = Stopwatch.GetTimestamp();
      long nowNs = LinuxLibc.MonotonicNowNs();
      long after = Stopwatch.GetTimestamp();
      if (after - before >= tightest)
        continue;
      tightest = after - before;
      _originNs = nowNs;
      _originTicks = before + (after - before) / 2;
    }
  }

  private void CloseAllLocked()
  {
    foreach (Device device in _devices.Values)
      LinuxLibc.Close(device.Fd);
    _devices.Clear();
    _ignoredPaths.Clear();
    _devicesChanged = true;
    LinuxLibc.CloseNoThrow(_inotifyFd);
    LinuxLibc.CloseNoThrow(_wakeFd);
    _inotifyFd = -1;
    _wakeFd = -1;
  }

  private static Exception ErrnoException(string call) =>
    new InvalidOperationException(call + " failed. errno=" + Marshal.GetLastWin32Error());

  private static int[] CreateRecordedKeyCodes()
  {
    var codes = new List<int>();
    for (int code = 0; code < LinuxNativeInputKey.Capacity; code++)
    {
      if (LinuxNativeInputKey.IsRecorded(code))
        codes.Add(code);
    }
    return codes.ToArray();
  }
}
