using System;

namespace TUFReplay.Replay.Playback;

// A recorded hit carries the planet's absolute angles. During play, each hit starts the next floor
// from the exit angle wrapped to one turn (scrPlanet's hit: mod(exitAngle + pi, 2 pi)), but a start
// from a floor (scrPlanet.ScrubToFloorNumber, used by the level start and every checkpoint restart)
// starts from the floor's entry angle, which ADOFAI does not wrap. On such floors the planet can sit
// whole turns away from the recording. Written as is, the recorded angles make the hit count those
// turns as travelled time (lastHit += angle travelled / pi beats): the planet spins round once more
// and stays whole beats behind the song for the rest of the run. The recorded angles are moved by
// those turns first.
internal static class ReplayHitAngles
{
  private const double Turn = 2d * Math.PI;

  // Close enough to whole turns: the two exit angles of one floor differ only by the wrap.
  private const double Tolerance = 1e-3;

  // The whole turns from the recorded exit angle to the planet's own for the same floor, in radians;
  // zero when they are not whole turns apart.
  internal static double TurnsBetween(double planetTargetExitAngle, double recordedTargetExitAngle)
  {
    double difference = planetTargetExitAngle - recordedTargetExitAngle;
    if (double.IsNaN(difference) || double.IsInfinity(difference))
      return 0d;
    double turns = Math.Round(difference / Turn);
    if (turns == 0d || Math.Abs(difference - turns * Turn) > Tolerance)
      return 0d;
    return turns * Turn;
  }
}
