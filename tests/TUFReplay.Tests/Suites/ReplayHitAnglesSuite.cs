using TUFReplay.Replay.Playback;
using static TestFixture;

// A checkpoint start can leave the planet whole turns away from the recording's angles; recorded
// hits are moved by exactly those turns and by nothing else.
internal static class ReplayHitAnglesSuite
{
  private static ReplayHitContext Hit(int floor, int section, double angle) =>
    new ReplayHitContext(floor, angle, 0f, false, false, false, 0d, 0d, false, false, section, 0, 0L);

  internal static void RunAll()
  {
    double turn = 2d * Math.PI;
    Assert(ReplayHitAngles.TurnsBetween(Math.PI, -Math.PI) == turn, "Pi and minus pi are one turn apart.");
    Assert(ReplayHitAngles.TurnsBetween(-Math.PI, Math.PI) == -turn, "Minus pi and pi are one turn apart backwards.");
    Assert(ReplayHitAngles.TurnsBetween(1d + 2d * turn, 1d) == 2d * turn, "Two turns are kept.");
    Assert(ReplayHitAngles.TurnsBetween(1.25d, 1.25d) == 0d, "The same angle needs no move.");
    Assert(ReplayHitAngles.TurnsBetween(3.1416d, -3.1416d) == turn, "Logged angles a whole turn apart move by it.");
    Assert(ReplayHitAngles.TurnsBetween(1d + turn + 0.01d, 1d) == 0d, "Angles not whole turns apart are left.");
    Assert(ReplayHitAngles.TurnsBetween(double.NaN, 1d) == 0d, "An unknown angle is left.");

    // After a seek every hit from the planet's floor on is still to play, an early one that the
    // song position has already passed included: passed over, it left the planet circling its floor.
    ReplayHitContext early = Hit(floor: 120, section: 0, angle: -0.6d);
    Assert(!ReplayHitContextPlayer.IsBeforePlaybackPosition(early, 120, 0), "An early hit on the floor still plays.");
    Assert(ReplayHitContextPlayer.IsBeforePlaybackPosition(early, 121, 0), "A hit on an earlier floor is passed.");
    Assert(!ReplayHitContextPlayer.IsBeforePlaybackPosition(early, 119, 0), "A hit on a later floor waits.");
    Assert(
      ReplayHitContextPlayer.IsBeforePlaybackPosition(Hit(floor: 120, section: 1, angle: 0d), 120, 2),
      "A hit of an earlier free roam section is passed."
    );
    Console.WriteLine("TUFReplay replay hit angle tests passed.");
  }
}
