namespace TUFReplay.Replay.Playback;

/// <summary>
/// The judgment ADOFAI gives the hit the replay is applying right now. ReplayHitMarginPatch returns
/// it from ADOFAI's judgment functions. Main thread only.
/// </summary>
internal static class ReplayHitMarginOverride
{
  private static bool _active;
  private static HitMargin _margin;

  internal static void Begin(HitMargin? margin)
  {
    _margin = margin.GetValueOrDefault();
    _active = margin.HasValue;
  }

  internal static void End()
  {
    _active = false;
  }

  internal static bool TryGet(out HitMargin margin)
  {
    margin = _margin;
    return _active;
  }
}
