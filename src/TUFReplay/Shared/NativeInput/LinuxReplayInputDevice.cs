using System;

namespace TUFReplay.Shared.NativeInput;

// The uinput device replays press keys through. SkyHook lists /dev/input once, when ADOFAI
// turns async input on in its first scene, so the device must exist before that: it is
// created when the mod loads. It is never destroyed while the game runs: SkyHook stops its
// whole hook when a device it reads disappears. The kernel removes it when the game exits.
internal static class LinuxReplayInputDevice
{
  private static readonly TimeSpan ReadableTimeout = TimeSpan.FromSeconds(1);
  private static readonly object Gate = new object();
  private static bool _attempted;
  private static LinuxUinputDevice _device;
  private static string _failure;

  public static void InitializeAtGameStart()
  {
    if (!Native.LinuxLibc.IsSupportedProcess)
      return;
    lock (Gate)
    {
      if (_attempted)
        return;
      _attempted = true;
      if (!LinuxUinputDevice.TryCreate(LinuxUinputDevice.DeviceName, out _device, out _failure))
      {
        Main.Instance?.Log("[Replay/Input] Replay input device unavailable. reason=" + _failure);
        return;
      }
      bool readable = _device.WaitUntilReadable(ReadableTimeout);
      Main.Instance?.Log(
        "[Replay/Input] Replay input device created. node="
          + (_device.EventNodePath ?? "unknown")
          + ", readable="
          + readable
      );
    }
  }

  public static bool TryGet(out LinuxUinputDevice device, out string failure)
  {
    lock (Gate)
    {
      device = _device;
      failure = _device != null ? null : _failure ?? "uinput_not_initialized";
      return _device != null;
    }
  }
}
