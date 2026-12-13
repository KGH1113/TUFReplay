using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using TUFReplay.Replay.NativeInput;
using TUFReplay.Shared.Native;

namespace TUFReplay.Shared.NativeInput;

// A virtual keyboard and mouse on /dev/uinput. Its events enter the kernel like a real
// device's, so SkyHook (evdev) and the display server (libinput) both see replayed keys.
internal sealed unsafe class LinuxUinputDevice : IDisposable
{
  public const string DeviceName = "TUFReplay replay input";
  private const string UinputPath = "/dev/uinput";
  private const string SysfsInputRoot = "/sys/devices/virtual/input/";
  private const ushort BusVirtual = 0x06;
  private const int SetupNameLength = 80;
  private const int SetupSize = 8 + SetupNameLength + 4;
  private const int SysNameLength = 64;
  private static readonly ulong SetEventBit = LinuxLibc.IoctlRequest(LinuxLibc.IoctlWrite, 'U', 100, sizeof(int));
  private static readonly ulong SetKeyBit = LinuxLibc.IoctlRequest(LinuxLibc.IoctlWrite, 'U', 101, sizeof(int));
  private static readonly ulong SetRelativeBit = LinuxLibc.IoctlRequest(LinuxLibc.IoctlWrite, 'U', 102, sizeof(int));
  private static readonly ulong DeviceSetup = LinuxLibc.IoctlRequest(LinuxLibc.IoctlWrite, 'U', 3, SetupSize);
  private static readonly ulong DeviceCreate = LinuxLibc.IoctlRequest(LinuxLibc.IoctlNone, 'U', 1, 0);
  private static readonly ulong DeviceDestroy = LinuxLibc.IoctlRequest(LinuxLibc.IoctlNone, 'U', 2, 0);
  private static readonly ulong GetSysName = LinuxLibc.IoctlRequest(LinuxLibc.IoctlRead, 'U', 44, SysNameLength);
  private static readonly bool[] Emittable = CreateEmittableKeys();

  private readonly object _gate = new object();
  private byte[] _writeBuffer = new byte[32 * 2 * LinuxEvdev.EventSize];
  private int _fd;

  private LinuxUinputDevice(int fd, string eventNodePath)
  {
    _fd = fd;
    EventNodePath = eventNodePath;
  }

  /// <summary>The /dev/input/event* node of this device, or null when sysfs did not name it.</summary>
  public string EventNodePath { get; }

  public static bool IsEmittable(int code) => code >= 0 && code < Emittable.Length && Emittable[code];

  public static bool TryCreate(string name, out LinuxUinputDevice device, out string failure)
  {
    device = null;
    if (!LinuxLibc.IsSupportedProcess)
    {
      failure = "uinput_requires_x86_64_linux";
      return false;
    }
    int fd = LinuxLibc.Open(
      UinputPath,
      LinuxLibc.OpenWriteOnly | LinuxLibc.OpenNonBlocking | LinuxLibc.OpenCloseOnExec
    );
    if (fd < 0)
    {
      int error = Marshal.GetLastWin32Error();
      failure =
        error == LinuxLibc.ErrorAccess || error == LinuxLibc.ErrorPermission ? "uinput_permission_denied"
        : error == LinuxLibc.ErrorNoEntry || error == LinuxLibc.ErrorNoDevice ? "uinput_missing"
        : "uinput_open_failed errno=" + error;
      return false;
    }
    try
    {
      Configure(fd, name);
      if (LinuxLibc.Ioctl(fd, DeviceCreate, null) < 0)
        throw ErrnoException("UI_DEV_CREATE");
      device = new LinuxUinputDevice(fd, FindEventNode(fd));
      failure = null;
      return true;
    }
    catch (Exception exception)
    {
      LinuxLibc.Close(fd);
      failure = "uinput_setup_failed: " + exception.Message;
      return false;
    }
  }

  // SkyHook gives up on evdev entirely when any node is unreadable, and udev applies the
  // input group a moment after the node appears. Returns false if it never became readable.
  public bool WaitUntilReadable(TimeSpan timeout)
  {
    if (EventNodePath == null)
      return false;
    Stopwatch elapsed = Stopwatch.StartNew();
    while (LinuxLibc.Access(EventNodePath, LinuxLibc.ReadAccess) != 0)
    {
      if (elapsed.Elapsed >= timeout)
        return false;
      Thread.Sleep(5);
    }
    return true;
  }

  public NativeInputEmitResult Emit(NativeInputEmission[] emissions, int offset, int count)
  {
    lock (_gate)
    {
      if (_fd < 0)
        return new NativeInputEmitResult(0, LinuxLibc.ErrorNoDevice);
      int required = count * 2 * LinuxEvdev.EventSize;
      if (_writeBuffer.Length < required)
        _writeBuffer = new byte[Math.Max(required, _writeBuffer.Length * 2)];
      for (int i = 0; i < count; i++)
      {
        NativeInputEmission emission = emissions[offset + i];
        if (!IsEmittable(emission.Key))
          return new NativeInputEmitResult(0, -1);
        // One SYN_REPORT per transition keeps each one a separate packet, as a real key is.
        int position = i * 2 * LinuxEvdev.EventSize;
        LinuxEvdev.WriteEvent(
          _writeBuffer,
          position,
          LinuxEvdev.TypeKey,
          (ushort)emission.Key,
          emission.Down ? LinuxEvdev.KeyPressed : LinuxEvdev.KeyReleased
        );
        LinuxEvdev.WriteEvent(
          _writeBuffer,
          position + LinuxEvdev.EventSize,
          LinuxEvdev.TypeSync,
          LinuxEvdev.SyncReport,
          0
        );
      }
      long written;
      fixed (byte* buffer = _writeBuffer)
        written = (long)LinuxLibc.Write(_fd, buffer, (UIntPtr)required);
      if (written < 0)
        return new NativeInputEmitResult(0, Marshal.GetLastWin32Error());
      int emitted = (int)(written / (2 * LinuxEvdev.EventSize));
      return new NativeInputEmitResult(emitted, emitted == count ? 0 : -1);
    }
  }

  public void Dispose()
  {
    lock (_gate)
    {
      if (_fd < 0)
        return;
      LinuxLibc.Ioctl(_fd, DeviceDestroy, null);
      LinuxLibc.Close(_fd);
      _fd = -1;
    }
  }

  private static void Configure(int fd, string name)
  {
    SetBit(fd, SetEventBit, LinuxEvdev.TypeKey, "UI_SET_EVBIT(EV_KEY)");
    for (int code = 0; code < Emittable.Length; code++)
    {
      if (Emittable[code])
        SetBit(fd, SetKeyBit, code, "UI_SET_KEYBIT");
    }
    // Without pointer axes libinput would not treat the mouse buttons as a pointer's.
    SetBit(fd, SetEventBit, LinuxEvdev.TypeRelative, "UI_SET_EVBIT(EV_REL)");
    SetBit(fd, SetRelativeBit, LinuxEvdev.RelativeX, "UI_SET_RELBIT(REL_X)");
    SetBit(fd, SetRelativeBit, LinuxEvdev.RelativeY, "UI_SET_RELBIT(REL_Y)");

    byte* setup = stackalloc byte[SetupSize];
    for (int i = 0; i < SetupSize; i++)
      setup[i] = 0;
    *(ushort*)setup = BusVirtual;
    *(ushort*)(setup + 6) = 1;
    byte[] nameBytes = Encoding.ASCII.GetBytes(name ?? DeviceName);
    for (int i = 0; i < nameBytes.Length && i < SetupNameLength - 1; i++)
      setup[8 + i] = nameBytes[i];
    if (LinuxLibc.Ioctl(fd, DeviceSetup, setup) < 0)
      throw ErrnoException("UI_DEV_SETUP");
  }

  private static void SetBit(int fd, ulong request, int bit, string call)
  {
    if (LinuxLibc.IoctlValue(fd, request, (IntPtr)bit) < 0)
      throw ErrnoException(call);
  }

  private static string FindEventNode(int fd)
  {
    byte* sysName = stackalloc byte[SysNameLength];
    if (LinuxLibc.Ioctl(fd, GetSysName, sysName) < 0)
      return null;
    string inputName = Marshal.PtrToStringAnsi((IntPtr)sysName);
    if (string.IsNullOrEmpty(inputName))
      return null;
    try
    {
      foreach (string entry in Directory.GetDirectories(SysfsInputRoot + inputName, "event*"))
        return "/dev/input/" + Path.GetFileName(entry);
    }
    catch (IOException) { }
    catch (UnauthorizedAccessException) { }
    return null;
  }

  // Keys a player could bind, plus the mouse buttons. Escape stays out like on macOS, and so
  // do power, volume and other system keys that a replay must never press.
  private static bool[] CreateEmittableKeys()
  {
    var keys = new bool[LinuxNativeInputKey.Capacity];
    foreach (int code in NativeInputKeyCodeMapper.LinuxMappedKeyCodes())
      keys[code] = true;
    // Layout keys with no Unity name: 102nd, Japanese and Korean IME keys, keypad extras.
    foreach (int code in new[] { 85, 86, 89, 90, 91, 92, 93, 94, 95, 117, 118, 121, 122, 123, 124, 179, 180 })
      keys[code] = true;
    keys[LinuxNativeInputKey.Escape] = false;
    return keys;
  }

  private static Exception ErrnoException(string call) =>
    new InvalidOperationException(call + " failed. errno=" + Marshal.GetLastWin32Error());
}
