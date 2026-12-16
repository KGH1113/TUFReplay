using System;

namespace TUFReplay.Replay.Playback;

internal readonly struct ReplayHitPosition
{
  internal readonly int Floor;
  internal readonly int Section;
  internal readonly double Angle;

  internal ReplayHitPosition(int floor, int section, double angle)
  {
    Floor = floor;
    Section = section;
    Angle = angle;
  }

  internal static ReplayHitPosition Current(scrController controller)
  {
    scrPlanet planet = controller.chosenPlanet;
    return new ReplayHitPosition(
      controller.currFloor.seqID,
      controller.curFreeRoamSection,
      RelativeAngle(planet.angle, planet.targetExitAngle, controller.playerOne.planetarySystem.isCW)
    );
  }

  // Match the precision and sign used when the hit was recorded.
  internal static float RelativeAngle(double angle, double target, bool clockwise) =>
    (float)(angle - target) * (clockwise ? 1f : -1f);
}

// A stalled game frame can give several different hits the same time. The planet determines
// which of them to play. Read its new floor, direction and angle after each switch, even when
// the next hit (for example a midspin) can be played in the very same frame.
internal sealed class ReplayHitSequence<TController>
{
  private readonly Func<int, ReplayHitPosition> _target;
  private readonly Func<TController, ReplayHitPosition> _current;
  private readonly Func<TController, int, bool> _play;

  internal ReplayHitSequence(
    int count,
    Func<int, ReplayHitPosition> target,
    Func<TController, ReplayHitPosition> current,
    Func<TController, int, bool> play
  )
  {
    Count = count;
    _target = target;
    _current = current;
    _play = play;
  }

  internal int Count { get; }
  internal int NextIndex { get; set; }
  internal bool Finished => NextIndex >= Count;

  internal HitContextTickResult Tick(TController controller, bool finishLastHit = false)
  {
    int played = 0;
    int ignoredFalseResults = 0;
    while (!Finished)
    {
      ReplayHitPosition next = _target(NextIndex);
      ReplayHitPosition current = _current(controller);
      int comparison = ReplayHitContextPlayer.ComparePlaybackPosition(
        current.Floor,
        current.Section,
        next.Floor,
        next.Section
      );
      if (comparison > 0)
        return HitContextTickResult.Failed(
          (played == 0 ? "mismatch floor=" : "mismatch after hit floor=")
            + current.Floor
            + ", expected="
            + next.Floor
            + ", freeRoam="
            + current.Section
            + ", expectedFreeRoam="
            + next.Section
        );
      if (comparison < 0)
        break;
      // A render can run out of frames on the very last hit. Never skip a floor,
      // cross a section or advance an earlier hit to finish the recording.
      bool reached = current.Angle >= next.Angle;
      if (!reached && !(finishLastHit && NextIndex == Count - 1))
        break;

      if (!_play(controller, NextIndex))
        ignoredFalseResults++;
      NextIndex++;
      played++;
    }
    return played > 0 ? HitContextTickResult.Played(played, ignoredFalseResults) : HitContextTickResult.None;
  }
}
