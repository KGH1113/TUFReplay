using TUFReplay.Shared.NativeInput;

namespace TUFReplay.Replay.NativeInput;

// Replays evdev codes through the game-lifetime uinput device (LinuxReplayInputDevice).
internal sealed class LinuxUinputNativeInputEmitter : INativeInputEmitter
{
  private readonly LinuxUinputDevice _device;

  public LinuxUinputNativeInputEmitter(LinuxUinputDevice device)
  {
    _device = device;
  }

  public bool IsSupported(int key) => LinuxUinputDevice.IsEmittable(key);

  public NativeInputEmitResult EmitBatch(NativeInputEmission[] emissions, int offset, int count)
  {
    if (emissions == null || offset < 0 || count < 0 || offset > emissions.Length - count)
      return new NativeInputEmitResult(0, -1);
    if (count == 0)
      return new NativeInputEmitResult(0);
    return _device.Emit(emissions, offset, count);
  }
}
