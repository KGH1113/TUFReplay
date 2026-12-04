namespace TUFReplay.Shared.NativeInput;

// Linux recordings store evdev codes (linux/input-event-codes.h): keyboard keys in 1..255 and
// the mouse buttons BTN_LEFT..BTN_EXTRA. SkyHook reads the same codes, so they replay as is.
internal static class LinuxNativeInputKey
{
  public const int KeyboardFirst = 1;
  public const int KeyboardLast = 0xFF;
  public const int Escape = 1;
  public const int MouseLeft = 0x110;
  public const int MouseRight = 0x111;
  public const int MouseMiddle = 0x112;
  public const int MouseSide = 0x113;
  public const int MouseExtra = 0x114;
  public const int Capacity = MouseExtra + 1;

  public static bool IsKeyboardKey(int code) => code >= KeyboardFirst && code <= KeyboardLast;

  public static bool IsMouseButton(int code) => code >= MouseLeft && code <= MouseExtra;

  public static bool IsRecorded(int code) => IsKeyboardKey(code) || IsMouseButton(code);
}
