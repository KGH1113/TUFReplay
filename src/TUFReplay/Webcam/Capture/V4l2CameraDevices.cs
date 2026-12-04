using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using TUFReplay.Shared.Native;
using TUFReplay.Webcam.Models;

namespace TUFReplay.Webcam.Capture;

// Lists Linux cameras and their modes with the kernel's V4L2 ioctls, the same data FFmpeg's
// v4l2 input negotiates from. FFmpeg's own listing (-list_formats) leaves out frame rates.
internal static unsafe class V4l2CameraDevices
{
  private const string DeviceDirectory = "/dev";
  private const string StableDeviceDirectory = "/dev/v4l/by-id";
  private const uint BufferTypeVideoCapture = 1;
  private const uint CapabilityVideoCapture = 0x00000001;
  private const uint CapabilityDeviceCaps = 0x80000000;
  private const uint FormatFlagEmulated = 0x0002;
  private const uint SizeDiscrete = 1;
  private const uint IntervalDiscrete = 1;
  private const int MaxModes = 512;

  // struct v4l2_capability, v4l2_fmtdesc, v4l2_frmsizeenum and v4l2_frmivalenum on 64-bit.
  private const int CapabilitySize = 104;
  private const int FormatSize = 64;
  private const int FrameSizeSize = 44;
  private const int FrameIntervalSize = 52;
  private static readonly ulong QueryCapability = Request(LinuxLibc.IoctlRead, 0, CapabilitySize);
  private static readonly ulong EnumerateFormats = Request(LinuxLibc.IoctlRead | LinuxLibc.IoctlWrite, 2, FormatSize);
  private static readonly ulong EnumerateFrameSizes = Request(
    LinuxLibc.IoctlRead | LinuxLibc.IoctlWrite,
    74,
    FrameSizeSize
  );
  private static readonly ulong EnumerateFrameIntervals = Request(
    LinuxLibc.IoctlRead | LinuxLibc.IoctlWrite,
    75,
    FrameIntervalSize
  );

  // V4L2 fourcc → the name FFmpeg's v4l2 -input_format takes. Formats FFmpeg cannot read
  // are left out rather than tried.
  private static readonly Dictionary<uint, (string Name, bool Compressed)> Formats = new Dictionary<
    uint,
    (string, bool)
  >
  {
    { FourCc("MJPG"), ("mjpeg", true) },
    { FourCc("JPEG"), ("mjpeg", true) },
    { FourCc("H264"), ("h264", true) },
    { FourCc("YUYV"), ("yuyv422", false) },
    { FourCc("UYVY"), ("uyvy422", false) },
    { FourCc("NV12"), ("nv12", false) },
    { FourCc("YU12"), ("yuv420p", false) },
    { FourCc("422P"), ("yuv422p", false) },
    { FourCc("RGB3"), ("rgb24", false) },
    { FourCc("BGR3"), ("bgr24", false) },
    { FourCc("GREY"), ("gray", false) },
  };

  /// <summary>
  /// Capture devices, named by the driver. A device's id is its /dev/v4l/by-id link when it
  /// has one, so a camera keeps its id when it is plugged into another port or the /dev/video
  /// numbers move.
  /// </summary>
  public static List<WebcamDevice> List(out int denied)
  {
    denied = 0;
    var devices = new List<WebcamDevice>();
    if (!LinuxLibc.IsSupportedProcess)
      return devices;
    Dictionary<string, string> stableIds = ReadStableIds();
    string[] nodes;
    try
    {
      nodes = Directory.GetFiles(DeviceDirectory, "video*");
    }
    catch (IOException)
    {
      return devices;
    }
    catch (UnauthorizedAccessException)
    {
      return devices;
    }
    Array.Sort(nodes, CompareNodes);
    foreach (string node in nodes)
    {
      int fd = LinuxLibc.Open(node, LinuxLibc.OpenReadWrite | LinuxLibc.OpenNonBlocking | LinuxLibc.OpenCloseOnExec);
      if (fd < 0)
      {
        int error = Marshal.GetLastWin32Error();
        if (error == LinuxLibc.ErrorAccess || error == LinuxLibc.ErrorPermission)
          denied++;
        continue;
      }
      try
      {
        if (!TryReadCapture(fd, out string name) || !HasReadableFormat(fd))
          continue;
        devices.Add(
          new WebcamDevice { Id = stableIds.TryGetValue(node, out string stable) ? stable : node, Name = name }
        );
      }
      finally
      {
        LinuxLibc.Close(fd);
      }
    }
    return devices;
  }

  /// <summary>Every format, size and frame rate the device lists that FFmpeg can read.</summary>
  public static List<FfmpegCameraMode> ListModes(string device, Action<string> log = null)
  {
    var modes = new List<FfmpegCameraMode>();
    if (!LinuxLibc.IsSupportedProcess)
      return modes;
    int fd = LinuxLibc.Open(device, LinuxLibc.OpenReadWrite | LinuxLibc.OpenNonBlocking | LinuxLibc.OpenCloseOnExec);
    if (fd < 0)
      throw new IOException(OpenFailure(Marshal.GetLastWin32Error()));
    try
    {
      byte* format = stackalloc byte[FormatSize];
      for (uint formatIndex = 0; formatIndex < 64 && modes.Count < MaxModes; formatIndex++)
      {
        Clear(format, FormatSize);
        Write(format, 0, formatIndex);
        Write(format, 4, BufferTypeVideoCapture);
        if (LinuxLibc.Ioctl(fd, EnumerateFormats, format) < 0)
          break;
        uint pixelFormat = Read(format, 44);
        // libv4l's converted formats only exist through libv4l; FFmpeg reads the kernel's.
        if ((Read(format, 8) & FormatFlagEmulated) != 0 || !Formats.TryGetValue(pixelFormat, out var name))
          continue;
        AddSizes(fd, pixelFormat, name.Name, name.Compressed, modes);
      }
    }
    finally
    {
      LinuxLibc.Close(fd);
    }
    log?.Invoke("Camera V4L2 modes: " + modes.Count + " readable by FFmpeg on " + device);
    return modes;
  }

  public static string OpenFailure(int error) =>
    error == LinuxLibc.ErrorAccess || error == LinuxLibc.ErrorPermission
      ? "Linux did not let TUFReplay open the camera. Add your account to the video group, sign in again, and reconnect the camera."
      : "The camera could not be opened (errno " + error + "). Reconnect it or choose another camera.";

  private static void AddSizes(int fd, uint pixelFormat, string format, bool compressed, List<FfmpegCameraMode> modes)
  {
    byte* size = stackalloc byte[FrameSizeSize];
    for (uint index = 0; index < 256 && modes.Count < MaxModes; index++)
    {
      Clear(size, FrameSizeSize);
      Write(size, 0, index);
      Write(size, 4, pixelFormat);
      if (LinuxLibc.Ioctl(fd, EnumerateFrameSizes, size) < 0)
        return;
      if (Read(size, 8) == SizeDiscrete)
      {
        AddRates(fd, pixelFormat, (int)Read(size, 12), (int)Read(size, 16), format, compressed, modes);
        continue;
      }
      // A continuous or stepwise range: like the DirectShow listing, request its endpoints
      // only rather than invent a size the driver might reject.
      AddRates(fd, pixelFormat, (int)Read(size, 12), (int)Read(size, 24), format, compressed, modes);
      AddRates(fd, pixelFormat, (int)Read(size, 16), (int)Read(size, 28), format, compressed, modes);
      return;
    }
  }

  private static void AddRates(
    int fd,
    uint pixelFormat,
    int width,
    int height,
    string format,
    bool compressed,
    List<FfmpegCameraMode> modes
  )
  {
    if (width < 2 || height < 2 || width > 16384 || height > 16384)
      return;
    byte* interval = stackalloc byte[FrameIntervalSize];
    for (uint index = 0; index < 64 && modes.Count < MaxModes; index++)
    {
      Clear(interval, FrameIntervalSize);
      Write(interval, 0, index);
      Write(interval, 4, pixelFormat);
      Write(interval, 8, (uint)width);
      Write(interval, 12, (uint)height);
      if (LinuxLibc.Ioctl(fd, EnumerateFrameIntervals, interval) < 0)
        return;
      if (Read(interval, 16) == IntervalDiscrete)
      {
        Add(Read(interval, 20), Read(interval, 24));
        continue;
      }
      // A range of intervals: the fastest and the slowest end.
      Add(Read(interval, 20), Read(interval, 24));
      Add(Read(interval, 28), Read(interval, 32));
      return;
    }

    void Add(uint numerator, uint denominator)
    {
      // The interval is seconds per frame.
      if (numerator == 0 || denominator == 0)
        return;
      if (FfmpegCameraFrameRate.TryCreate(denominator / (double)numerator, out FfmpegCameraFrameRate rate))
        modes.Add(new FfmpegCameraMode(width, height, rate, format, compressed, FfmpegCameraInputKind.V4l2));
    }
  }

  private static bool TryReadCapture(int fd, out string name)
  {
    name = null;
    byte* capability = stackalloc byte[CapabilitySize];
    Clear(capability, CapabilitySize);
    if (LinuxLibc.Ioctl(fd, QueryCapability, capability) < 0)
      return false;
    uint capabilities = Read(capability, 84);
    // A UVC camera also has a metadata node; only the node's own capabilities tell them apart.
    uint deviceCapabilities = (capabilities & CapabilityDeviceCaps) != 0 ? Read(capability, 88) : capabilities;
    if ((deviceCapabilities & CapabilityVideoCapture) == 0)
      return false;
    name = ReadString(capability + 16, 32);
    if (string.IsNullOrWhiteSpace(name))
      name = ReadString(capability, 16);
    return !string.IsNullOrWhiteSpace(name);
  }

  private static bool HasReadableFormat(int fd)
  {
    byte* format = stackalloc byte[FormatSize];
    for (uint index = 0; index < 64; index++)
    {
      Clear(format, FormatSize);
      Write(format, 0, index);
      Write(format, 4, BufferTypeVideoCapture);
      if (LinuxLibc.Ioctl(fd, EnumerateFormats, format) < 0)
        return false;
      if ((Read(format, 8) & FormatFlagEmulated) == 0 && Formats.ContainsKey(Read(format, 44)))
        return true;
    }
    return false;
  }

  // /dev/videoN → /dev/v4l/by-id/<link>. udev names the links after the device's USB
  // vendor, product and serial, so they survive replugging.
  private static Dictionary<string, string> ReadStableIds()
  {
    var ids = new Dictionary<string, string>(StringComparer.Ordinal);
    string[] links;
    try
    {
      links = Directory.GetFiles(StableDeviceDirectory);
    }
    catch (IOException)
    {
      return ids;
    }
    catch (UnauthorizedAccessException)
    {
      return ids;
    }
    Array.Sort(links, StringComparer.Ordinal);
    byte* target = stackalloc byte[512];
    foreach (string link in links)
    {
      long length = (long)LinuxLibc.ReadLink(link, target, (UIntPtr)511);
      if (length <= 0)
        continue;
      string relative = Encoding.UTF8.GetString(target, (int)length);
      string node = Path.GetFullPath(Path.Combine(StableDeviceDirectory, relative));
      if (!ids.ContainsKey(node))
        ids[node] = link;
    }
    return ids;
  }

  // /dev/video2 before /dev/video10.
  private static int CompareNodes(string left, string right)
  {
    int leftNumber = NodeNumber(left);
    int rightNumber = NodeNumber(right);
    return leftNumber != rightNumber ? leftNumber.CompareTo(rightNumber) : string.CompareOrdinal(left, right);
  }

  private static int NodeNumber(string node)
  {
    string name = Path.GetFileName(node);
    return name.Length > 5 && int.TryParse(name.Substring(5), out int number) ? number : int.MaxValue;
  }

  private static ulong Request(uint direction, uint number, int size) =>
    LinuxLibc.IoctlRequest(direction, 'V', number, (uint)size);

  private static uint FourCc(string code) =>
    (uint)code[0] | ((uint)code[1] << 8) | ((uint)code[2] << 16) | ((uint)code[3] << 24);

  private static void Clear(byte* buffer, int length)
  {
    for (int i = 0; i < length; i++)
      buffer[i] = 0;
  }

  private static uint Read(byte* buffer, int offset) => *(uint*)(buffer + offset);

  private static void Write(byte* buffer, int offset, uint value) => *(uint*)(buffer + offset) = value;

  private static string ReadString(byte* buffer, int capacity)
  {
    int length = 0;
    while (length < capacity && buffer[length] != 0)
      length++;
    return Encoding.UTF8.GetString(buffer, length).Trim();
  }
}
