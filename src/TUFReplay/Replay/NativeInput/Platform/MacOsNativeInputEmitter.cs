using System;
using System.Runtime.InteropServices;
using TUFReplay.Shared.NativeInput;

namespace TUFReplay.Replay.NativeInput;

public sealed class MacOsNativeInputEmitter : INativeInputEmitter, INativeInputUnheldRelease, IReplayWorkerResource
{
  private const int EscapeKeyCode = 0x35;
  private const int PrivateSourceState = -1;
  private const uint PermitAllEvents = 1 | 2 | 4; // mouse, keyboard, system-defined
  private const uint SuppressionInterval = 0;
  private const uint RemoteMouseDrag = 1;
  private const string Quartz = "/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices";
  private readonly Action<IntPtr> _post;
  private ReplaySource _source;
  private CGEventFlags _modifierFlags;

  public MacOsNativeInputEmitter()
    : this(ev => CGEventPost(CGEventTapLocation.HID, ev)) { }

  internal MacOsNativeInputEmitter(Action<IntPtr> post)
  {
    _post = post ?? throw new ArgumentNullException(nameof(post));
  }

  private sealed class ReplaySource : SafeHandle
  {
    public ReplaySource()
      : base(IntPtr.Zero, true)
    {
      SetHandle(CGEventSourceCreate(PrivateSourceState));
      if (IsInvalid)
        return;

      // A dense replay can post another event before the previous suppression
      // interval ends. Always allow local hardware, including during a drag.
      CGEventSourceSetLocalEventsSuppressionInterval(handle, 0d);
      CGEventSourceSetLocalEventsFilterDuringSuppressionState(handle, PermitAllEvents, SuppressionInterval);
      CGEventSourceSetLocalEventsFilterDuringSuppressionState(handle, PermitAllEvents, RemoteMouseDrag);
    }

    public override bool IsInvalid => handle == IntPtr.Zero;

    protected override bool ReleaseHandle()
    {
      CFRelease(handle);
      return true;
    }
  }

  void IReplayWorkerResource.ReleaseWorkerResources()
  {
    _source?.Dispose();
    _source = null;
    _modifierFlags = CGEventFlags.None;
  }

  private enum CGEventTapLocation
  {
    HID = 0,
  }

  [Flags]
  private enum CGEventFlags : ulong
  {
    None = 0,
    NonCoalesced = 0x100,
    MaskAlphaShift = 0x00010000,
    MaskShift = 0x00020000,
    MaskControl = 0x00040000,
    MaskAlternate = 0x00080000,
    MaskCommand = 0x00100000,
  }

  [DllImport(Quartz)]
  private static extern IntPtr CGEventSourceCreate(int id);

  [DllImport(Quartz)]
  private static extern void CGEventSourceSetLocalEventsSuppressionInterval(IntPtr source, double seconds);

  [DllImport(Quartz)]
  private static extern void CGEventSourceSetLocalEventsFilterDuringSuppressionState(
    IntPtr source,
    uint mask,
    uint state
  );

  [DllImport(Quartz)]
  private static extern IntPtr CGEventCreateKeyboardEvent(
    ReplaySource source,
    ushort virtualKey,
    [MarshalAs(UnmanagedType.I1)] bool keyDown
  );

  [StructLayout(LayoutKind.Sequential)]
  private struct CGPoint
  {
    public double X;
    public double Y;
  }

  [DllImport(Quartz)]
  private static extern IntPtr CGEventCreate(IntPtr source);

  [DllImport(Quartz)]
  private static extern CGPoint CGEventGetLocation(IntPtr eventRef);

  [DllImport(Quartz)]
  private static extern IntPtr CGEventCreateMouseEvent(ReplaySource source, uint type, CGPoint position, uint button);

  [DllImport(Quartz)]
  private static extern void CGEventSetFlags(IntPtr eventRef, CGEventFlags flags);

  [DllImport(Quartz)]
  private static extern void CGEventPost(CGEventTapLocation tap, IntPtr eventRef);

  [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
  private static extern void CFRelease(IntPtr cf);

  public bool IsSupported(int key)
  {
    return key >= 0 && key < MacOsNativeInputKey.Capacity && !IsBlockedKey(key);
  }

  // Not the modifiers and Caps Lock (0x36..0x3F) or the JIS input-method keys (Eisu, Kana).
  public bool CanReleaseUnheld(int key) =>
    IsSupported(key)
    && !MacOsNativeInputKey.IsMouseButton(key)
    && (key < 0x36 || key > 0x3F)
    && key != 0x66
    && key != 0x68;

  public NativeInputEmitResult EmitBatch(NativeInputEmission[] emissions, int offset, int count)
  {
    if (emissions == null || offset < 0 || count < 0 || offset > emissions.Length - count)
      return new NativeInputEmitResult(0, -1);
    if (count == 0)
      return new NativeInputEmitResult(0);

    for (int i = 0; i < count; i++)
    {
      NativeInputEmission emission = emissions[offset + i];
      if (!IsSupported(emission.Key))
        return new NativeInputEmitResult(i, -1);

      int nativeKey = emission.NativeCode >= 0 ? emission.NativeCode : emission.Key;
      if (nativeKey < 0 || nativeKey >= MacOsNativeInputKey.Capacity)
        return new NativeInputEmitResult(i, -1);
      _source ??= new ReplaySource();
      if (_source.IsInvalid)
        return new NativeInputEmitResult(i, -1);
      CGEventFlags nextFlags =
        emission.Synthetic ? (CGEventFlags)SyntheticFlags((ulong)_modifierFlags, nativeKey, emission.Down)
        : emission.NativeCode >= 0 ? (CGEventFlags)emission.NativeFlags
        : GetNextModifierFlags(emission.Key, emission.Down);
      // The capture's mouse/pen coalescing mode is not a keyboard modifier.
      nextFlags &= ~CGEventFlags.NonCoalesced;
      IntPtr ev = MacOsNativeInputKey.IsMouseButton(nativeKey)
        ? CreateMouseButtonEvent(_source, nativeKey - MacOsNativeInputKey.MouseButtonBase, emission.Down)
        : CGEventCreateKeyboardEvent(_source, (ushort)nativeKey, emission.Down);
      if (ev == IntPtr.Zero)
        return new NativeInputEmitResult(i, -1);

      try
      {
        CGEventSetFlags(ev, nextFlags);
        _post(ev);
        _modifierFlags = nextFlags;
      }
      finally
      {
        CFRelease(ev);
      }
    }

    return new NativeInputEmitResult(count);
  }

  private static bool IsBlockedKey(int key)
  {
    return key == EscapeKeyCode;
  }

  private static IntPtr CreateMouseButtonEvent(ReplaySource source, int button, bool down)
  {
    IntPtr current = CGEventCreate(IntPtr.Zero);
    if (current == IntPtr.Zero)
      return IntPtr.Zero;
    try
    {
      uint type =
        button == 0 ? (down ? 1u : 2u)
        : button == 1 ? (down ? 3u : 4u)
        : (down ? 25u : 26u);
      return CGEventCreateMouseEvent(source, type, CGEventGetLocation(current), (uint)button);
    }
    finally
    {
      CFRelease(current);
    }
  }

  private const ulong ShiftFlag = 0x00020000;
  private const ulong ControlFlag = 0x00040000;
  private const ulong AlternateFlag = 0x00080000;
  private const ulong CommandFlag = 0x00100000;
  private const ulong SecondaryFnFlag = 0x00800000;

  // The flags of a key event the replay makes itself: what was last posted, with this key's own
  // modifier bits set or cleared. A modifier carries a side-specific NX_DEVICE*KEYMASK bit (as the
  // recorder reads them) and a flag both sides share, which stays while the other side is down.
  // Caps Lock is a toggle and other keys change no modifier, so their flags stay as they are.
  internal static ulong SyntheticFlags(ulong current, int key, bool down)
  {
    ulong side;
    ulong bothSides;
    ulong shared;
    switch (key)
    {
      case 0x3B:
        (side, bothSides, shared) = (0x0001, 0x2001, ControlFlag);
        break;
      case 0x3E:
        (side, bothSides, shared) = (0x2000, 0x2001, ControlFlag);
        break;
      case 0x38:
        (side, bothSides, shared) = (0x0002, 0x0006, ShiftFlag);
        break;
      case 0x3C:
        (side, bothSides, shared) = (0x0004, 0x0006, ShiftFlag);
        break;
      case 0x37:
        (side, bothSides, shared) = (0x0008, 0x0018, CommandFlag);
        break;
      case 0x36:
        (side, bothSides, shared) = (0x0010, 0x0018, CommandFlag);
        break;
      case 0x3A:
        (side, bothSides, shared) = (0x0020, 0x0060, AlternateFlag);
        break;
      case 0x3D:
        (side, bothSides, shared) = (0x0040, 0x0060, AlternateFlag);
        break;
      case 0x3F:
        return down ? current | SecondaryFnFlag : current & ~SecondaryFnFlag;
      default:
        return current;
    }
    ulong next = down ? current | side : current & ~side;
    return (next & bothSides) != 0 ? next | shared : next & ~shared;
  }

  private CGEventFlags GetNextModifierFlags(int key, bool down)
  {
    if (!TryGetModifierFlag(key, out CGEventFlags flag))
    {
      return _modifierFlags;
    }

    return down ? _modifierFlags | flag : _modifierFlags & ~flag;
  }

  private static bool TryGetModifierFlag(int key, out CGEventFlags flag)
  {
    switch (key)
    {
      case 0x39:
        flag = CGEventFlags.MaskAlphaShift;
        return true;

      case 0x38:
      case 0x3C:
        flag = CGEventFlags.MaskShift;
        return true;

      case 0x3B:
      case 0x3E:
        flag = CGEventFlags.MaskControl;
        return true;

      case 0x3A:
      case 0x3D:
        flag = CGEventFlags.MaskAlternate;
        return true;

      case 0x36:
      case 0x37:
        flag = CGEventFlags.MaskCommand;
        return true;

      default:
        flag = CGEventFlags.None;
        return false;
    }
  }
}
