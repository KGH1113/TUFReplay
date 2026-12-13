using TUFReplay.Shared.NativeInput;

namespace TUFReplay.Replay.NativeInput;

// Replays evdev codes through the game-lifetime uinput device (LinuxReplayInputDevice).
internal sealed class LinuxUinputNativeInputEmitter : INativeInputEmitter, INativeInputUnheldRelease
{
  private readonly LinuxUinputDevice _device;

  public LinuxUinputNativeInputEmitter(LinuxUinputDevice device)
  {
    _device = device;
  }

  public bool IsSupported(int key) => LinuxUinputDevice.IsEmittable(key);

  public bool CanReleaseUnheld(int key) =>
    IsSupported(key) && !LinuxNativeInputKey.IsMouseButton(key) && !ActsAlone(key);

  // evdev codes of the modifiers (Ctrl, Shift, Alt, Meta), lock keys and input-method keys
  // (Zenkaku/Hankaku, Katakana, Hiragana, Henkan, Katakana/Hiragana, Muhenkan, Hangeul, Hanja).
  private static bool ActsAlone(int key)
  {
    switch (key)
    {
      case 29:
      case 42:
      case 54:
      case 56:
      case 58:
      case 69:
      case 70:
      case 85:
      case 90:
      case 91:
      case 92:
      case 93:
      case 94:
      case 97:
      case 100:
      case 122:
      case 123:
      case 125:
      case 126:
        return true;
      default:
        return false;
    }
  }

  public NativeInputEmitResult EmitBatch(NativeInputEmission[] emissions, int offset, int count)
  {
    if (emissions == null || offset < 0 || count < 0 || offset > emissions.Length - count)
      return new NativeInputEmitResult(0, -1);
    if (count == 0)
      return new NativeInputEmitResult(0);
    return _device.Emit(emissions, offset, count);
  }
}
