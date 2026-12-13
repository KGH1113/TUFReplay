using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using TUFReplay.Replay.Models;

namespace TUFReplay.Shared.NativeInput;

internal static class NativeInputKeyCodeMapper
{
  public const string NativeKeySpace = "os-native-key-code";
  private static readonly Dictionary<LogicalKeyboardKey, ushort> MacVirtualKeyCodes = new Dictionary<
    LogicalKeyboardKey,
    ushort
  >
  {
    { LogicalKeyboardKey.A, 0x00 },
    { LogicalKeyboardKey.S, 0x01 },
    { LogicalKeyboardKey.D, 0x02 },
    { LogicalKeyboardKey.F, 0x03 },
    { LogicalKeyboardKey.H, 0x04 },
    { LogicalKeyboardKey.G, 0x05 },
    { LogicalKeyboardKey.Z, 0x06 },
    { LogicalKeyboardKey.X, 0x07 },
    { LogicalKeyboardKey.C, 0x08 },
    { LogicalKeyboardKey.V, 0x09 },
    { LogicalKeyboardKey.B, 0x0B },
    { LogicalKeyboardKey.Q, 0x0C },
    { LogicalKeyboardKey.W, 0x0D },
    { LogicalKeyboardKey.E, 0x0E },
    { LogicalKeyboardKey.R, 0x0F },
    { LogicalKeyboardKey.Y, 0x10 },
    { LogicalKeyboardKey.T, 0x11 },
    { LogicalKeyboardKey.Alpha1, 0x12 },
    { LogicalKeyboardKey.Alpha2, 0x13 },
    { LogicalKeyboardKey.Alpha3, 0x14 },
    { LogicalKeyboardKey.Alpha4, 0x15 },
    { LogicalKeyboardKey.Alpha6, 0x16 },
    { LogicalKeyboardKey.Alpha5, 0x17 },
    { LogicalKeyboardKey.Equal, 0x18 },
    { LogicalKeyboardKey.Alpha9, 0x19 },
    { LogicalKeyboardKey.Alpha7, 0x1A },
    { LogicalKeyboardKey.Minus, 0x1B },
    { LogicalKeyboardKey.Alpha8, 0x1C },
    { LogicalKeyboardKey.Alpha0, 0x1D },
    { LogicalKeyboardKey.RightBrace, 0x1E },
    { LogicalKeyboardKey.O, 0x1F },
    { LogicalKeyboardKey.U, 0x20 },
    { LogicalKeyboardKey.LeftBrace, 0x21 },
    { LogicalKeyboardKey.I, 0x22 },
    { LogicalKeyboardKey.P, 0x23 },
    { LogicalKeyboardKey.Enter, 0x24 },
    { LogicalKeyboardKey.L, 0x25 },
    { LogicalKeyboardKey.J, 0x26 },
    { LogicalKeyboardKey.Apostrophe, 0x27 },
    { LogicalKeyboardKey.K, 0x28 },
    { LogicalKeyboardKey.Semicolon, 0x29 },
    { LogicalKeyboardKey.BackSlash, 0x2A },
    { LogicalKeyboardKey.Comma, 0x2B },
    { LogicalKeyboardKey.Slash, 0x2C },
    { LogicalKeyboardKey.N, 0x2D },
    { LogicalKeyboardKey.M, 0x2E },
    { LogicalKeyboardKey.Dot, 0x2F },
    { LogicalKeyboardKey.Tab, 0x30 },
    { LogicalKeyboardKey.Space, 0x31 },
    { LogicalKeyboardKey.Grave, 0x32 },
    { LogicalKeyboardKey.Backspace, 0x33 },
    { LogicalKeyboardKey.Escape, 0x35 },
    { LogicalKeyboardKey.RSuper, 0x36 },
    { LogicalKeyboardKey.Super, 0x37 },
    { LogicalKeyboardKey.LShift, 0x38 },
    { LogicalKeyboardKey.CapsLock, 0x39 },
    { LogicalKeyboardKey.LAlt, 0x3A },
    { LogicalKeyboardKey.LControl, 0x3B },
    { LogicalKeyboardKey.RShift, 0x3C },
    { LogicalKeyboardKey.RAlt, 0x3D },
    { LogicalKeyboardKey.RControl, 0x3E },
    { LogicalKeyboardKey.F17, 0x40 },
    { LogicalKeyboardKey.KeypadDot, 0x41 },
    { LogicalKeyboardKey.KeypadAsterisk, 0x43 },
    { LogicalKeyboardKey.KeypadPlus, 0x45 },
    { LogicalKeyboardKey.KeypadSlash, 0x4B },
    { LogicalKeyboardKey.KeypadEnter, 0x4C },
    { LogicalKeyboardKey.KeypadMinus, 0x4E },
    { LogicalKeyboardKey.F18, 0x4F },
    { LogicalKeyboardKey.F19, 0x50 },
    { LogicalKeyboardKey.Keypad0, 0x52 },
    { LogicalKeyboardKey.Keypad1, 0x53 },
    { LogicalKeyboardKey.Keypad2, 0x54 },
    { LogicalKeyboardKey.Keypad3, 0x55 },
    { LogicalKeyboardKey.Keypad4, 0x56 },
    { LogicalKeyboardKey.Keypad5, 0x57 },
    { LogicalKeyboardKey.Keypad6, 0x58 },
    { LogicalKeyboardKey.Keypad7, 0x59 },
    { LogicalKeyboardKey.F20, 0x5A },
    { LogicalKeyboardKey.Keypad8, 0x5B },
    { LogicalKeyboardKey.Keypad9, 0x5C },
    { LogicalKeyboardKey.F5, 0x60 },
    { LogicalKeyboardKey.F6, 0x61 },
    { LogicalKeyboardKey.F7, 0x62 },
    { LogicalKeyboardKey.F3, 0x63 },
    { LogicalKeyboardKey.F8, 0x64 },
    { LogicalKeyboardKey.F9, 0x65 },
    { LogicalKeyboardKey.F11, 0x67 },
    { LogicalKeyboardKey.F13, 0x69 },
    { LogicalKeyboardKey.F16, 0x6A },
    { LogicalKeyboardKey.F14, 0x6B },
    { LogicalKeyboardKey.F10, 0x6D },
    { LogicalKeyboardKey.F12, 0x6F },
    { LogicalKeyboardKey.F15, 0x71 },
    { LogicalKeyboardKey.Insert, 0x72 },
    { LogicalKeyboardKey.Home, 0x73 },
    { LogicalKeyboardKey.PageUp, 0x74 },
    { LogicalKeyboardKey.Delete, 0x75 },
    { LogicalKeyboardKey.End, 0x77 },
    { LogicalKeyboardKey.F2, 0x78 },
    { LogicalKeyboardKey.PageDown, 0x79 },
    { LogicalKeyboardKey.F1, 0x7A },
    { LogicalKeyboardKey.ArrowLeft, 0x7B },
    { LogicalKeyboardKey.ArrowRight, 0x7C },
    { LogicalKeyboardKey.ArrowDown, 0x7D },
    { LogicalKeyboardKey.ArrowUp, 0x7E },
    { LogicalKeyboardKey.Mouse0, 128 },
    { LogicalKeyboardKey.Mouse1, 129 },
    { LogicalKeyboardKey.Mouse2, 130 },
    { LogicalKeyboardKey.Mouse3, 131 },
    { LogicalKeyboardKey.Mouse4, 132 },
  };
  private static readonly Dictionary<ushort, LogicalKeyboardKey> MacVirtualKeyLabels = CreateReverseMap(
    MacVirtualKeyCodes
  );

  // evdev codes from linux/input-event-codes.h. Menu is KEY_COMPOSE, the PC Application key.
  private static readonly Dictionary<LogicalKeyboardKey, ushort> LinuxKeyCodes = new Dictionary<
    LogicalKeyboardKey,
    ushort
  >
  {
    { LogicalKeyboardKey.Escape, 1 },
    { LogicalKeyboardKey.Alpha1, 2 },
    { LogicalKeyboardKey.Alpha2, 3 },
    { LogicalKeyboardKey.Alpha3, 4 },
    { LogicalKeyboardKey.Alpha4, 5 },
    { LogicalKeyboardKey.Alpha5, 6 },
    { LogicalKeyboardKey.Alpha6, 7 },
    { LogicalKeyboardKey.Alpha7, 8 },
    { LogicalKeyboardKey.Alpha8, 9 },
    { LogicalKeyboardKey.Alpha9, 10 },
    { LogicalKeyboardKey.Alpha0, 11 },
    { LogicalKeyboardKey.Minus, 12 },
    { LogicalKeyboardKey.Equal, 13 },
    { LogicalKeyboardKey.Backspace, 14 },
    { LogicalKeyboardKey.Tab, 15 },
    { LogicalKeyboardKey.Q, 16 },
    { LogicalKeyboardKey.W, 17 },
    { LogicalKeyboardKey.E, 18 },
    { LogicalKeyboardKey.R, 19 },
    { LogicalKeyboardKey.T, 20 },
    { LogicalKeyboardKey.Y, 21 },
    { LogicalKeyboardKey.U, 22 },
    { LogicalKeyboardKey.I, 23 },
    { LogicalKeyboardKey.O, 24 },
    { LogicalKeyboardKey.P, 25 },
    { LogicalKeyboardKey.LeftBrace, 26 },
    { LogicalKeyboardKey.RightBrace, 27 },
    { LogicalKeyboardKey.Enter, 28 },
    { LogicalKeyboardKey.LControl, 29 },
    { LogicalKeyboardKey.A, 30 },
    { LogicalKeyboardKey.S, 31 },
    { LogicalKeyboardKey.D, 32 },
    { LogicalKeyboardKey.F, 33 },
    { LogicalKeyboardKey.G, 34 },
    { LogicalKeyboardKey.H, 35 },
    { LogicalKeyboardKey.J, 36 },
    { LogicalKeyboardKey.K, 37 },
    { LogicalKeyboardKey.L, 38 },
    { LogicalKeyboardKey.Semicolon, 39 },
    { LogicalKeyboardKey.Apostrophe, 40 },
    { LogicalKeyboardKey.Grave, 41 },
    { LogicalKeyboardKey.LShift, 42 },
    { LogicalKeyboardKey.BackSlash, 43 },
    { LogicalKeyboardKey.Z, 44 },
    { LogicalKeyboardKey.X, 45 },
    { LogicalKeyboardKey.C, 46 },
    { LogicalKeyboardKey.V, 47 },
    { LogicalKeyboardKey.B, 48 },
    { LogicalKeyboardKey.N, 49 },
    { LogicalKeyboardKey.M, 50 },
    { LogicalKeyboardKey.Comma, 51 },
    { LogicalKeyboardKey.Dot, 52 },
    { LogicalKeyboardKey.Slash, 53 },
    { LogicalKeyboardKey.RShift, 54 },
    { LogicalKeyboardKey.KeypadAsterisk, 55 },
    { LogicalKeyboardKey.LAlt, 56 },
    { LogicalKeyboardKey.Space, 57 },
    { LogicalKeyboardKey.CapsLock, 58 },
    { LogicalKeyboardKey.F1, 59 },
    { LogicalKeyboardKey.F2, 60 },
    { LogicalKeyboardKey.F3, 61 },
    { LogicalKeyboardKey.F4, 62 },
    { LogicalKeyboardKey.F5, 63 },
    { LogicalKeyboardKey.F6, 64 },
    { LogicalKeyboardKey.F7, 65 },
    { LogicalKeyboardKey.F8, 66 },
    { LogicalKeyboardKey.F9, 67 },
    { LogicalKeyboardKey.F10, 68 },
    { LogicalKeyboardKey.NumLock, 69 },
    { LogicalKeyboardKey.ScrollLock, 70 },
    { LogicalKeyboardKey.Keypad7, 71 },
    { LogicalKeyboardKey.Keypad8, 72 },
    { LogicalKeyboardKey.Keypad9, 73 },
    { LogicalKeyboardKey.KeypadMinus, 74 },
    { LogicalKeyboardKey.Keypad4, 75 },
    { LogicalKeyboardKey.Keypad5, 76 },
    { LogicalKeyboardKey.Keypad6, 77 },
    { LogicalKeyboardKey.KeypadPlus, 78 },
    { LogicalKeyboardKey.Keypad1, 79 },
    { LogicalKeyboardKey.Keypad2, 80 },
    { LogicalKeyboardKey.Keypad3, 81 },
    { LogicalKeyboardKey.Keypad0, 82 },
    { LogicalKeyboardKey.KeypadDot, 83 },
    { LogicalKeyboardKey.F11, 87 },
    { LogicalKeyboardKey.F12, 88 },
    { LogicalKeyboardKey.KeypadEnter, 96 },
    { LogicalKeyboardKey.RControl, 97 },
    { LogicalKeyboardKey.KeypadSlash, 98 },
    { LogicalKeyboardKey.PrintScreen, 99 },
    { LogicalKeyboardKey.RAlt, 100 },
    { LogicalKeyboardKey.Home, 102 },
    { LogicalKeyboardKey.ArrowUp, 103 },
    { LogicalKeyboardKey.PageUp, 104 },
    { LogicalKeyboardKey.ArrowLeft, 105 },
    { LogicalKeyboardKey.ArrowRight, 106 },
    { LogicalKeyboardKey.End, 107 },
    { LogicalKeyboardKey.ArrowDown, 108 },
    { LogicalKeyboardKey.PageDown, 109 },
    { LogicalKeyboardKey.Insert, 110 },
    { LogicalKeyboardKey.Delete, 111 },
    { LogicalKeyboardKey.PauseBreak, 119 },
    { LogicalKeyboardKey.Super, 125 },
    { LogicalKeyboardKey.RSuper, 126 },
    { LogicalKeyboardKey.Menu, 127 },
    { LogicalKeyboardKey.F13, 183 },
    { LogicalKeyboardKey.F14, 184 },
    { LogicalKeyboardKey.F15, 185 },
    { LogicalKeyboardKey.F16, 186 },
    { LogicalKeyboardKey.F17, 187 },
    { LogicalKeyboardKey.F18, 188 },
    { LogicalKeyboardKey.F19, 189 },
    { LogicalKeyboardKey.F20, 190 },
    { LogicalKeyboardKey.F21, 191 },
    { LogicalKeyboardKey.F22, 192 },
    { LogicalKeyboardKey.F23, 193 },
    { LogicalKeyboardKey.F24, 194 },
    { LogicalKeyboardKey.Mouse0, 0x110 },
    { LogicalKeyboardKey.Mouse1, 0x111 },
    { LogicalKeyboardKey.Mouse2, 0x112 },
    { LogicalKeyboardKey.Mouse3, 0x113 },
    { LogicalKeyboardKey.Mouse4, 0x114 },
  };
  private static readonly Dictionary<ushort, LogicalKeyboardKey> LinuxKeyLabels = CreateLinuxKeyLabels();

  public static List<RecordedInput> NormalizeForPlayback(
    List<RecordedInput> inputs,
    ReplayMetadata meta,
    out int dropped
  )
  {
    dropped = 0;
    if (inputs == null)
      return new List<RecordedInput>();

    string currentPlatform = CurrentPlatform();
    if (
      currentPlatform != "unsupported"
      && !string.Equals(meta.inputNativePlatform, currentPlatform, StringComparison.OrdinalIgnoreCase)
    )
      return ConvertNativePlatform(inputs, meta.inputNativePlatform, currentPlatform, out dropped);
    return inputs;
  }

  internal static List<RecordedInput> ConvertNativePlatform(
    List<RecordedInput> inputs,
    string sourcePlatform,
    string targetPlatform,
    out int dropped
  )
  {
    dropped = 0;
    List<RecordedInput> converted = new List<RecordedInput>(inputs.Count);
    foreach (RecordedInput input in inputs)
    {
      if (
        !TryGetSourceLogicalKey(sourcePlatform, input, out LogicalKeyboardKey label)
        || !TryConvertLogicalKey(targetPlatform, label, out int currentKey)
      )
      {
        dropped++;
        continue;
      }

      RecordInputFlags flags = input.Flags & ~RecordInputFlags.ExtendedKey;
      if (IsPlatform(targetPlatform, "windows") && WindowsNativeInputKey.IsExtendedLabel(label))
        flags |= RecordInputFlags.ExtendedKey;
      converted.Add(new RecordedInput(input.TimeUs, currentKey, flags));
    }
    return converted;
  }

  private static bool TryGetSourceLogicalKey(string sourcePlatform, RecordedInput input, out LogicalKeyboardKey label)
  {
    label = LogicalKeyboardKey.Unknown;
    int nativeKey = input.Key;
    if (nativeKey < 0 || nativeKey > ushort.MaxValue)
      return false;
    if (IsPlatform(sourcePlatform, "macos"))
      return MacVirtualKeyLabels.TryGetValue((ushort)nativeKey, out label);
    if (IsPlatform(sourcePlatform, "linux"))
      return LinuxKeyLabels.TryGetValue((ushort)nativeKey, out label);
    if (!IsPlatform(sourcePlatform, "windows"))
      return false;
    if (nativeKey == 0x0D && input.ExtendedKey)
    {
      label = LogicalKeyboardKey.KeypadEnter;
      return true;
    }
    if (TryGetWindowsPhysicalKeyLabel(input, out label))
      return true;
    return TryGetWindowsKeyLabel(nativeKey, out label);
  }

  // Some layouts give a key a virtual key no Unity key names. Korean layouts send Right Alt
  // and Right Ctrl as the Hangul (0x15) and Hanja (0x19) IME keys, and Num Lock off turns
  // keypad 5 into Clear (0x0C). The recorded scan code still names the physical key. A
  // state snapshot records no scan code. These stay source-side only, so converting a label
  // back to a Windows key still finds VK_RMENU, VK_RCONTROL and VK_NUMPAD5.
  private static bool TryGetWindowsPhysicalKeyLabel(RecordedInput input, out LogicalKeyboardKey label)
  {
    bool extended = input.ExtendedKey || (input.NativeFlags & 0x01UL) != 0;
    switch (input.Key)
    {
      case 0x15 when input.NativeCode < 0 || (input.NativeCode == 0x38 && extended):
        label = LogicalKeyboardKey.RAlt;
        return true;
      case 0x19 when input.NativeCode < 0 || (input.NativeCode == 0x1D && extended):
        label = LogicalKeyboardKey.RControl;
        return true;
      case 0x0C when input.NativeCode < 0 || (input.NativeCode == 0x4C && !extended):
        label = LogicalKeyboardKey.Keypad5;
        return true;
      default:
        label = LogicalKeyboardKey.Unknown;
        return false;
    }
  }

  /// <summary>Whether recordings from <paramref name="sourcePlatform"/> can name their keys at all.</summary>
  public static bool IsSupportedSourcePlatform(string sourcePlatform) =>
    IsPlatform(sourcePlatform, "windows") || IsPlatform(sourcePlatform, "macos") || IsPlatform(sourcePlatform, "linux");

  private static bool IsPlatform(string platform, string name) =>
    string.Equals(platform, name, StringComparison.OrdinalIgnoreCase);

  // A neutral export must resolve the recording's platform, never the host's
  // current platform. False means no Unity key names this key; callers decide
  // whether that key can be left out.
  public static bool TryGetUnityKeyName(string sourcePlatform, RecordedInput input, out string name)
  {
    name = null;
    if (!TryGetSourceLogicalKey(sourcePlatform, input, out LogicalKeyboardKey key))
      return false;
    name = key switch
    {
      LogicalKeyboardKey.Enter => "Return",
      LogicalKeyboardKey.Apostrophe => "Quote",
      LogicalKeyboardKey.ArrowDown => "DownArrow",
      LogicalKeyboardKey.ArrowLeft => "LeftArrow",
      LogicalKeyboardKey.ArrowRight => "RightArrow",
      LogicalKeyboardKey.ArrowUp => "UpArrow",
      LogicalKeyboardKey.BackSlash => "Backslash",
      LogicalKeyboardKey.Dot => "Period",
      LogicalKeyboardKey.Equal => "Equals",
      LogicalKeyboardKey.Grave => "BackQuote",
      LogicalKeyboardKey.KeypadAsterisk => "KeypadMultiply",
      LogicalKeyboardKey.KeypadDot => "KeypadPeriod",
      LogicalKeyboardKey.KeypadSlash => "KeypadDivide",
      LogicalKeyboardKey.LAlt => "LeftAlt",
      LogicalKeyboardKey.LControl => "LeftControl",
      LogicalKeyboardKey.LShift => "LeftShift",
      LogicalKeyboardKey.RAlt => "RightAlt",
      LogicalKeyboardKey.RControl => "RightControl",
      LogicalKeyboardKey.RShift => "RightShift",
      LogicalKeyboardKey.LeftBrace => "LeftBracket",
      LogicalKeyboardKey.RightBrace => "RightBracket",
      LogicalKeyboardKey.PauseBreak => "Pause",
      LogicalKeyboardKey.NumLock => "Numlock",
      LogicalKeyboardKey.PrintScreen => "Print",
      LogicalKeyboardKey.Super => sourcePlatform == "macos" ? "LeftCommand" : "LeftWindows",
      LogicalKeyboardKey.RSuper => sourcePlatform == "macos" ? "RightCommand" : "RightWindows",
      _ => key.ToString(),
    };
    return Enum.TryParse(name, out UnityEngine.KeyCode code) && code != UnityEngine.KeyCode.None;
  }

  private static bool TryGetWindowsKeyLabel(int key, out LogicalKeyboardKey label)
  {
    if (key >= 0x41 && key <= 0x5A)
    {
      LogicalKeyboardKey[] letters =
      {
        LogicalKeyboardKey.A,
        LogicalKeyboardKey.B,
        LogicalKeyboardKey.C,
        LogicalKeyboardKey.D,
        LogicalKeyboardKey.E,
        LogicalKeyboardKey.F,
        LogicalKeyboardKey.G,
        LogicalKeyboardKey.H,
        LogicalKeyboardKey.I,
        LogicalKeyboardKey.J,
        LogicalKeyboardKey.K,
        LogicalKeyboardKey.L,
        LogicalKeyboardKey.M,
        LogicalKeyboardKey.N,
        LogicalKeyboardKey.O,
        LogicalKeyboardKey.P,
        LogicalKeyboardKey.Q,
        LogicalKeyboardKey.R,
        LogicalKeyboardKey.S,
        LogicalKeyboardKey.T,
        LogicalKeyboardKey.U,
        LogicalKeyboardKey.V,
        LogicalKeyboardKey.W,
        LogicalKeyboardKey.X,
        LogicalKeyboardKey.Y,
        LogicalKeyboardKey.Z,
      };
      label = letters[key - 0x41];
      return true;
    }
    if (key >= 0x30 && key <= 0x39)
    {
      LogicalKeyboardKey[] digits =
      {
        LogicalKeyboardKey.Alpha0,
        LogicalKeyboardKey.Alpha1,
        LogicalKeyboardKey.Alpha2,
        LogicalKeyboardKey.Alpha3,
        LogicalKeyboardKey.Alpha4,
        LogicalKeyboardKey.Alpha5,
        LogicalKeyboardKey.Alpha6,
        LogicalKeyboardKey.Alpha7,
        LogicalKeyboardKey.Alpha8,
        LogicalKeyboardKey.Alpha9,
      };
      label = digits[key - 0x30];
      return true;
    }
    if (key >= 0x70 && key <= 0x87)
    {
      LogicalKeyboardKey[] functionKeys =
      {
        LogicalKeyboardKey.F1,
        LogicalKeyboardKey.F2,
        LogicalKeyboardKey.F3,
        LogicalKeyboardKey.F4,
        LogicalKeyboardKey.F5,
        LogicalKeyboardKey.F6,
        LogicalKeyboardKey.F7,
        LogicalKeyboardKey.F8,
        LogicalKeyboardKey.F9,
        LogicalKeyboardKey.F10,
        LogicalKeyboardKey.F11,
        LogicalKeyboardKey.F12,
        LogicalKeyboardKey.F13,
        LogicalKeyboardKey.F14,
        LogicalKeyboardKey.F15,
        LogicalKeyboardKey.F16,
        LogicalKeyboardKey.F17,
        LogicalKeyboardKey.F18,
        LogicalKeyboardKey.F19,
        LogicalKeyboardKey.F20,
        LogicalKeyboardKey.F21,
        LogicalKeyboardKey.F22,
        LogicalKeyboardKey.F23,
        LogicalKeyboardKey.F24,
      };
      label = functionKeys[key - 0x70];
      return true;
    }
    if (key >= 0x60 && key <= 0x69)
    {
      LogicalKeyboardKey[] keypadDigits =
      {
        LogicalKeyboardKey.Keypad0,
        LogicalKeyboardKey.Keypad1,
        LogicalKeyboardKey.Keypad2,
        LogicalKeyboardKey.Keypad3,
        LogicalKeyboardKey.Keypad4,
        LogicalKeyboardKey.Keypad5,
        LogicalKeyboardKey.Keypad6,
        LogicalKeyboardKey.Keypad7,
        LogicalKeyboardKey.Keypad8,
        LogicalKeyboardKey.Keypad9,
      };
      label = keypadDigits[key - 0x60];
      return true;
    }

    switch (key)
    {
      case 0x08:
        label = LogicalKeyboardKey.Backspace;
        return true;
      case 0x09:
        label = LogicalKeyboardKey.Tab;
        return true;
      case 0x0D:
        label = LogicalKeyboardKey.Enter;
        return true;
      case 0x13:
        label = LogicalKeyboardKey.PauseBreak;
        return true;
      case 0x14:
        label = LogicalKeyboardKey.CapsLock;
        return true;
      case 0x1B:
        label = LogicalKeyboardKey.Escape;
        return true;
      case 0x20:
        label = LogicalKeyboardKey.Space;
        return true;
      case 0x21:
        label = LogicalKeyboardKey.PageUp;
        return true;
      case 0x22:
        label = LogicalKeyboardKey.PageDown;
        return true;
      case 0x23:
        label = LogicalKeyboardKey.End;
        return true;
      case 0x24:
        label = LogicalKeyboardKey.Home;
        return true;
      case 0x25:
        label = LogicalKeyboardKey.ArrowLeft;
        return true;
      case 0x26:
        label = LogicalKeyboardKey.ArrowUp;
        return true;
      case 0x27:
        label = LogicalKeyboardKey.ArrowRight;
        return true;
      case 0x28:
        label = LogicalKeyboardKey.ArrowDown;
        return true;
      case 0x2C:
        label = LogicalKeyboardKey.PrintScreen;
        return true;
      case 0x2D:
        label = LogicalKeyboardKey.Insert;
        return true;
      case 0x2E:
        label = LogicalKeyboardKey.Delete;
        return true;
      case 0x5B:
        label = LogicalKeyboardKey.Super;
        return true;
      case 0x5C:
        label = LogicalKeyboardKey.RSuper;
        return true;
      case 0x5D:
        label = LogicalKeyboardKey.Menu;
        return true;
      case 0x6A:
        label = LogicalKeyboardKey.KeypadAsterisk;
        return true;
      case 0x6B:
        label = LogicalKeyboardKey.KeypadPlus;
        return true;
      case 0x6D:
        label = LogicalKeyboardKey.KeypadMinus;
        return true;
      case 0x6E:
        label = LogicalKeyboardKey.KeypadDot;
        return true;
      case 0x6F:
        label = LogicalKeyboardKey.KeypadSlash;
        return true;
      case 0x90:
        label = LogicalKeyboardKey.NumLock;
        return true;
      case 0x91:
        label = LogicalKeyboardKey.ScrollLock;
        return true;
      case 0xA0:
        label = LogicalKeyboardKey.LShift;
        return true;
      case 0xA1:
        label = LogicalKeyboardKey.RShift;
        return true;
      case 0xA2:
        label = LogicalKeyboardKey.LControl;
        return true;
      case 0xA3:
        label = LogicalKeyboardKey.RControl;
        return true;
      case 0xA4:
        label = LogicalKeyboardKey.LAlt;
        return true;
      case 0xA5:
        label = LogicalKeyboardKey.RAlt;
        return true;
      case 0xBA:
        label = LogicalKeyboardKey.Semicolon;
        return true;
      case 0xBB:
        label = LogicalKeyboardKey.Equal;
        return true;
      case 0xBC:
        label = LogicalKeyboardKey.Comma;
        return true;
      case 0xBD:
        label = LogicalKeyboardKey.Minus;
        return true;
      case 0xBE:
        label = LogicalKeyboardKey.Dot;
        return true;
      case 0xBF:
        label = LogicalKeyboardKey.Slash;
        return true;
      case 0xC0:
        label = LogicalKeyboardKey.Grave;
        return true;
      case 0xDB:
        label = LogicalKeyboardKey.LeftBrace;
        return true;
      case 0xDC:
        label = LogicalKeyboardKey.BackSlash;
        return true;
      case 0xDD:
        label = LogicalKeyboardKey.RightBrace;
        return true;
      case 0xDE:
        label = LogicalKeyboardKey.Apostrophe;
        return true;
      default:
        label = LogicalKeyboardKey.Unknown;
        return false;
    }
  }

  private static Dictionary<ushort, LogicalKeyboardKey> CreateReverseMap(Dictionary<LogicalKeyboardKey, ushort> source)
  {
    Dictionary<ushort, LogicalKeyboardKey> result = new Dictionary<ushort, LogicalKeyboardKey>();
    foreach (KeyValuePair<LogicalKeyboardKey, ushort> pair in source)
      result[pair.Value] = pair.Key;
    return result;
  }

  // Korean keyboards put Hangul (KEY_HANGEUL) and Hanja (KEY_HANJA) where Right Alt and Right
  // Ctrl sit, as Windows reports VK_HANGUL/VK_HANJA for those keys. Source side only, so a
  // label converted back to Linux still names KEY_RIGHTALT and KEY_RIGHTCTRL.
  private static Dictionary<ushort, LogicalKeyboardKey> CreateLinuxKeyLabels()
  {
    Dictionary<ushort, LogicalKeyboardKey> labels = CreateReverseMap(LinuxKeyCodes);
    labels[122] = LogicalKeyboardKey.RAlt;
    labels[123] = LogicalKeyboardKey.RControl;
    return labels;
  }

  /// <summary>The evdev codes that name a <see cref="LogicalKeyboardKey"/>.</summary>
  internal static IEnumerable<int> LinuxMappedKeyCodes()
  {
    foreach (ushort code in LinuxKeyCodes.Values)
      yield return code;
  }

  /// <summary>
  /// The Unity key of an input already normalized for playback on this machine
  /// (<see cref="NormalizeForPlayback"/>), so its native key is this platform's.
  /// </summary>
  internal static bool TryGetPlaybackKeyCode(RecordedInput input, out UnityEngine.KeyCode code)
  {
    code = UnityEngine.KeyCode.None;
    return TryGetUnityKeyName(CurrentPlatform(), input, out string name) && Enum.TryParse(name, out code);
  }

  private static string CurrentPlatform()
  {
    if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
      return "macos";
    if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
      return "windows";
    if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
      return "linux";
    return "unsupported";
  }

  public static bool TryConvertLogicalKey(LogicalKeyboardKey label, out int nativeKeyCode) =>
    TryConvertLogicalKey(CurrentPlatform(), label, out nativeKeyCode);

  internal static bool TryConvertLogicalKey(string targetPlatform, LogicalKeyboardKey label, out int nativeKeyCode)
  {
    nativeKeyCode = 0;
    if (label == LogicalKeyboardKey.Unknown)
      return false;

    if (IsPlatform(targetPlatform, "linux"))
    {
      if (LinuxKeyCodes.TryGetValue(label, out ushort linuxKeyCode))
      {
        nativeKeyCode = linuxKeyCode;
        return true;
      }

      return false;
    }

    if (IsPlatform(targetPlatform, "macos"))
    {
      if (MacVirtualKeyCodes.TryGetValue(label, out ushort macKeyCode))
      {
        nativeKeyCode = macKeyCode;
        return true;
      }

      return false;
    }

    if (IsPlatform(targetPlatform, "windows"))
    {
      if (label == LogicalKeyboardKey.KeypadEnter)
      {
        nativeKeyCode = 0x0D;
        return true;
      }

      for (int virtualKey = 1; virtualKey <= byte.MaxValue; virtualKey++)
      {
        if (TryGetWindowsKeyLabel(virtualKey, out LogicalKeyboardKey candidate) && candidate == label)
        {
          nativeKeyCode = virtualKey;
          return true;
        }
      }
      return false;
    }

    return false;
  }
}
