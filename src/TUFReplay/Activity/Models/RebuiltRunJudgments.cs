namespace TUFReplay.Activity.Models;

/// <summary>Judgment counts and X-Accuracy rebuilt for a saved run from its hit contexts.</summary>
public sealed class RebuiltRunJudgments
{
  public string RunId;
  public JudgmentCounts Counts;
  public float? XAccuracy;
}
