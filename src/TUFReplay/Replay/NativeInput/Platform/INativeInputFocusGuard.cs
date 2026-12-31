namespace TUFReplay.Replay.NativeInput;

// Called by the emitter thread. Implementations must not touch Unity.
internal interface IWorkerForegroundCheck
{
  bool IsStillForeground();
}

internal interface INativeInputFocusGuard
{
  bool IsStable(out string reason);

  bool IsForegroundTarget(out string reason);

  string Describe();
}
