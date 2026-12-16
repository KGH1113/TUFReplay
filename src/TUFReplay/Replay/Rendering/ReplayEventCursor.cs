using System;

namespace TUFReplay.Replay.Rendering;

internal sealed class ReplayEventCursor
{
  private readonly RecordedKeyEvent[] inputs;
  private int inputIndex;
  private long previousTimeUs = long.MinValue;

  public ReplayEventCursor(RecordedKeyEvent[] inputs)
  {
    this.inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
  }

  // Countdown keys drive visual input before the player can accept gameplay hits.
  public void AdvanceInputsTo(long timeUs, Action<RecordedKeyEvent> input)
  {
    if (timeUs < previousTimeUs)
      throw new InvalidOperationException("An export timeline cannot move backwards.");
    previousTimeUs = timeUs;
    while (inputIndex < inputs.Length && inputs[inputIndex].TimeUs <= timeUs)
    {
      input(inputs[inputIndex]);
      inputIndex++;
    }
  }
}
