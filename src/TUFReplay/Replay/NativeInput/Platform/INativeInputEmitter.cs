namespace TUFReplay.Replay.NativeInput;

// Resources opened lazily by a replay worker live until its last key-up.
internal interface IReplayWorkerResource
{
  void ReleaseWorkerResources();
}

public interface INativeInputEmitter
{
  bool IsSupported(int key);

  NativeInputEmitResult EmitBatch(NativeInputEmission[] emissions, int offset, int count);
}

public readonly struct NativeInputEmitResult
{
  public readonly int Emitted;
  public readonly int NativeError;

  public bool Complete(int requested) => Emitted == requested;

  public NativeInputEmitResult(int emitted, int nativeError = 0)
  {
    Emitted = emitted;
    NativeError = nativeError;
  }
}
