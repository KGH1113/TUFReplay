namespace TUFReplay.Replay.NativeInput;

public readonly struct NativeInputEmission
{
  public readonly int Key;
  public readonly bool Down;
  public readonly bool ExtendedKey;
  public readonly int NativeCode;
  public readonly ulong NativeFlags;

  // Made by the replay itself (a seek, a pause, a stop) rather than read from the recording. Its
  // recorded flags belong to another moment: a release made from the press would carry the press's
  // modifier flags, which on macOS tell the system the modifier is still down.
  public readonly bool Synthetic;

  public NativeInputEmission(
    int key,
    bool down,
    bool extendedKey = false,
    int nativeCode = -1,
    ulong nativeFlags = 0,
    bool synthetic = false
  )
  {
    Key = key;
    Down = down;
    ExtendedKey = extendedKey;
    NativeCode = nativeCode;
    NativeFlags = nativeFlags;
    Synthetic = synthetic;
  }
}
