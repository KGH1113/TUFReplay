using System;
using System.Runtime.InteropServices;

namespace TUFReplay.Shared.Native;

// glibc calls for the Linux evdev and uinput paths (x86_64 only, the only Linux build ADOFAI
// ships). Bind the soname: Unity's Mono maps "libc" itself, but the .NET test host would try
// the libc.so linker script and fail.
internal static unsafe class LinuxLibc
{
  private const string Library = "libc.so.6";

  public const int OpenReadOnly = 0x0;
  public const int OpenWriteOnly = 0x1;
  public const int OpenReadWrite = 0x2;
  public const int OpenCreate = 0x40;
  public const int OpenExclusive = 0x80;
  public const int OpenNonBlocking = 0x800;
  public const int OpenCloseOnExec = 0x80000;

  public const int ReadAccess = 4;

  public const int ErrorPermission = 1;
  public const int ErrorNoEntry = 2;
  public const int ErrorInterrupted = 4;
  public const int ErrorAccess = 13;
  public const int ErrorAgain = 11;
  public const int ErrorNoDevice = 19;

  public const short PollIn = 0x1;
  public const short PollError = 0x8;
  public const short PollHangUp = 0x10;
  public const short PollInvalid = 0x20;

  public const int ClockMonotonic = 1;
  public const int TimerAbsoluteTime = 1;
  public const int SetTimerSlack = 29;

  public const uint InotifyAttrib = 0x4;
  public const uint InotifyMovedTo = 0x80;
  public const uint InotifyCreate = 0x100;
  public const uint InotifyDelete = 0x200;

  [StructLayout(LayoutKind.Sequential)]
  public struct PollFd
  {
    public int Fd;
    public short Events;
    public short Revents;
  }

  [StructLayout(LayoutKind.Sequential)]
  public struct TimeSpec
  {
    public long Seconds;
    public long Nanoseconds;
  }

  public static bool IsSupportedProcess => IntPtr.Size == 8 && RuntimeInformation.IsOSPlatform(OSPlatform.Linux);

  [DllImport(Library, EntryPoint = "open", SetLastError = true)]
  public static extern int Open([MarshalAs(UnmanagedType.LPStr)] string path, int flags);

  // open with O_CREAT: the mode applies as the file is made.
  [DllImport(Library, EntryPoint = "open", SetLastError = true)]
  public static extern int Create([MarshalAs(UnmanagedType.LPStr)] string path, int flags, int mode);

  [DllImport(Library, EntryPoint = "mkdir", SetLastError = true)]
  public static extern int MakeDirectory([MarshalAs(UnmanagedType.LPStr)] string path, int mode);

  [DllImport(Library, EntryPoint = "close", SetLastError = true)]
  public static extern int Close(int fd);

  [DllImport(Library, EntryPoint = "read", SetLastError = true)]
  public static extern IntPtr Read(int fd, void* buffer, UIntPtr count);

  [DllImport(Library, EntryPoint = "write", SetLastError = true)]
  public static extern IntPtr Write(int fd, void* buffer, UIntPtr count);

  [DllImport(Library, EntryPoint = "ioctl", SetLastError = true)]
  public static extern int Ioctl(int fd, ulong request, void* argument);

  // For requests that take the int itself rather than a pointer (UI_SET_*BIT).
  [DllImport(Library, EntryPoint = "ioctl", SetLastError = true)]
  public static extern int IoctlValue(int fd, ulong request, IntPtr value);

  [DllImport(Library, EntryPoint = "poll", SetLastError = true)]
  public static extern int Poll(PollFd* fds, ulong count, int timeoutMs);

  [DllImport(Library, EntryPoint = "eventfd", SetLastError = true)]
  public static extern int EventFd(uint initialValue, int flags);

  [DllImport(Library, EntryPoint = "inotify_init1", SetLastError = true)]
  public static extern int InotifyInit(int flags);

  [DllImport(Library, EntryPoint = "inotify_add_watch", SetLastError = true)]
  public static extern int InotifyAddWatch(int fd, [MarshalAs(UnmanagedType.LPStr)] string path, uint mask);

  [DllImport(Library, EntryPoint = "readlink", SetLastError = true)]
  public static extern IntPtr ReadLink([MarshalAs(UnmanagedType.LPStr)] string path, byte* buffer, UIntPtr size);

  [DllImport(Library, EntryPoint = "access", SetLastError = true)]
  public static extern int Access([MarshalAs(UnmanagedType.LPStr)] string path, int mode);

  [DllImport(Library, EntryPoint = "clock_gettime", SetLastError = true)]
  public static extern int ClockGetTime(int clock, out TimeSpec time);

  // Returns the error number itself (EINTR when a signal interrupts it), not -1.
  [DllImport(Library, EntryPoint = "clock_nanosleep")]
  public static extern int ClockNanosleep(int clock, int flags, ref TimeSpec request, IntPtr remaining);

  [DllImport(Library, EntryPoint = "prctl", SetLastError = true)]
  public static extern int Prctl(int option, ulong argument2, ulong argument3, ulong argument4, ulong argument5);

  public static long MonotonicNowNs()
  {
    if (ClockGetTime(ClockMonotonic, out TimeSpec time) != 0)
      throw new InvalidOperationException(
        "clock_gettime(CLOCK_MONOTONIC) failed. errno=" + Marshal.GetLastWin32Error()
      );
    return time.Seconds * 1_000_000_000L + time.Nanoseconds;
  }

  public static void CloseNoThrow(int fd)
  {
    if (fd >= 0)
      Close(fd);
  }

  // _IOC(dir, type, nr, size) from asm-generic/ioctl.h.
  public static ulong IoctlRequest(uint direction, char type, uint number, uint size) =>
    ((ulong)direction << 30) | ((ulong)size << 16) | ((ulong)type << 8) | number;

  public const uint IoctlNone = 0;
  public const uint IoctlWrite = 1;
  public const uint IoctlRead = 2;
}
