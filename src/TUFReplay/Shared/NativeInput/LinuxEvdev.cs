using System;
using TUFReplay.Shared.Native;

namespace TUFReplay.Shared.NativeInput;

// struct input_event and the evdev ioctls on 64-bit Linux.
internal static class LinuxEvdev
{
  public const int EventSize = 24;
  public const ushort TypeSync = 0;
  public const ushort TypeKey = 1;
  public const ushort TypeRelative = 2;
  public const ushort SyncReport = 0;
  public const ushort SyncDropped = 3;
  public const ushort RelativeX = 0;
  public const ushort RelativeY = 1;
  public const int KeyReleased = 0;
  public const int KeyPressed = 1;
  public const int KeyRepeated = 2;
  public const int KeyMax = 0x2FF;
  public const int KeyBitsLength = (KeyMax + 8) / 8;
  public const int TypeBitsLength = 4;
  public const int NameLength = 256;

  public static readonly ulong SetClockId = LinuxLibc.IoctlRequest(LinuxLibc.IoctlWrite, 'E', 0xA0, sizeof(int));

  public static ulong GetBits(int eventType, int length) =>
    LinuxLibc.IoctlRequest(LinuxLibc.IoctlRead, 'E', (uint)(0x20 + eventType), (uint)length);

  public static ulong GetKeyState(int length) => LinuxLibc.IoctlRequest(LinuxLibc.IoctlRead, 'E', 0x18, (uint)length);

  public static ulong GetName(int length) => LinuxLibc.IoctlRequest(LinuxLibc.IoctlRead, 'E', 0x06, (uint)length);

  public static bool TestBit(byte[] bits, int bit) =>
    bit >= 0 && (bit >> 3) < bits.Length && (bits[bit >> 3] & (1 << (bit & 7))) != 0;

  public static void ReadEvent(
    byte[] buffer,
    int offset,
    out long timestampNs,
    out ushort type,
    out ushort code,
    out int value
  )
  {
    long seconds = BitConverter.ToInt64(buffer, offset);
    long microseconds = BitConverter.ToInt64(buffer, offset + 8);
    timestampNs = seconds * 1_000_000_000L + microseconds * 1_000L;
    type = BitConverter.ToUInt16(buffer, offset + 16);
    code = BitConverter.ToUInt16(buffer, offset + 18);
    value = BitConverter.ToInt32(buffer, offset + 20);
  }

  // The kernel stamps injected events itself, so the time fields stay zero.
  public static void WriteEvent(byte[] buffer, int offset, ushort type, ushort code, int value)
  {
    Array.Clear(buffer, offset, 16);
    buffer[offset + 16] = (byte)type;
    buffer[offset + 17] = (byte)(type >> 8);
    buffer[offset + 18] = (byte)code;
    buffer[offset + 19] = (byte)(code >> 8);
    buffer[offset + 20] = (byte)value;
    buffer[offset + 21] = (byte)(value >> 8);
    buffer[offset + 22] = (byte)(value >> 16);
    buffer[offset + 23] = (byte)(value >> 24);
  }
}
