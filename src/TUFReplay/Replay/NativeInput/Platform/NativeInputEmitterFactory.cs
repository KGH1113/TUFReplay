using System.Runtime.InteropServices;
using TUFReplay.Shared.NativeInput;

namespace TUFReplay.Replay.NativeInput;

public static class NativeInputEmitterFactory
{
  public static INativeInputEmitter Create()
  {
    return Create(NativeInputFocusGuardFactory.Create());
  }

  internal static INativeInputEmitter Create(INativeInputFocusGuard focusGuard)
  {
    if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
      return new MacOsNativeInputEmitter();

    if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
      return new WindowsNativeInputEmitter();

    if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
    {
      if (LinuxReplayInputDevice.TryGet(out LinuxUinputDevice device, out string failure))
        return new LinuxUinputNativeInputEmitter(device);
      Main.Instance?.Log("[Replay/Input] Replay keys cannot be pressed. reason=" + failure);
    }

    return new NoopNativeInputEmitter();
  }
}
