namespace TUFReplay.Replay.Seeking.Timeline;

// A recorded hit or miss of the replay, at its song position, for effects that judgments fire.
internal readonly struct TimelineGameplayHit
{
  internal readonly double SongPosition;
  internal readonly int FloorId;
  internal readonly HitMargin Margin;

  internal TimelineGameplayHit(double songPosition, int floorId, HitMargin margin)
  {
    SongPosition = songPosition;
    FloorId = floorId;
    Margin = margin;
  }
}

// A recorded key press or release of the replay, at its song position, for SetInputEvent events.
internal readonly struct TimelineKeyInput
{
  internal readonly double SongPosition;
  internal readonly bool Down;

  internal TimelineKeyInput(double songPosition, bool down)
  {
    SongPosition = songPosition;
    Down = down;
  }
}
