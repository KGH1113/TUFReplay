using System;
using System.Collections.Generic;
using TUFReplay.Activity.Models;
using TUFReplay.Replay.Playback;
using TUFReplay.Replay.Sessions;
using TUFReplay.Replay.Transport;
using TUFReplay.Shared.Compatibility;
using UnityEngine;

namespace TUFReplay.Replay.Playback;

public sealed class ReplayHitContextPlayer
{
  private readonly List<ReplayHitContext> _contexts;
  private readonly HitMargin?[] _recordedMargins;
  private int _nextIndex;

  public ReplayHitContextPlayer(List<ReplayHitContext> contexts, RunJudgmentSystem judgmentSystem)
  {
    _contexts = contexts ?? new List<ReplayHitContext>();
    _recordedMargins = ResolveRecordedMargins(_contexts, judgmentSystem);
  }

  // The judgment each hit gets when applied; see ReplayHitMarginPatch. Null leaves the hit to
  // ADOFAI: judgments that do not come from timing, and ones the running build does not have.
  private static HitMargin?[] ResolveRecordedMargins(List<ReplayHitContext> contexts, RunJudgmentSystem judgmentSystem)
  {
    var byRecordedValue = new HitMargin?[RecordedTimingJudgment.MaxCount];
    for (int value = 0; value < byRecordedValue.Length; value++)
    {
      string name = RecordedTimingJudgment.Name(value, judgmentSystem);
      if (name != null && Enum.IsDefined(typeof(HitMargin), name))
        byRecordedValue[value] = (HitMargin)Enum.Parse(typeof(HitMargin), name);
    }

    var margins = new HitMargin?[contexts.Count];
    for (int i = 0; i < margins.Length; i++)
    {
      int recorded = contexts[i].ResolvedHitMargin;
      if (recorded >= 0 && recorded < byRecordedValue.Length)
        margins[i] = byRecordedValue[recorded];
    }
    return margins;
  }

  public int Count => _contexts.Count;
  public int NextIndex => _nextIndex;
  public bool Finished => _nextIndex >= _contexts.Count;

  public void Reset()
  {
    _nextIndex = 0;
  }

  // Every hit from the planet's floor on is still to play. A seek puts the planet on the floor the
  // song position gives by the floors' entry times; a hit there that was early, and so already done
  // by that position, plays at once instead of being passed over. Passed over, it left the planet
  // circling that floor for good, waiting for the next floor's hit. ADOFAI moves its hit clock by
  // the floor's length, so playing it a moment late shifts no later hit.
  public int ResetTo(scrController controller)
  {
    _nextIndex = 0;

    if (controller == null || controller.currFloor == null || _contexts.Count == 0)
    {
      return _nextIndex;
    }

    int floor = controller.currFloor.seqID;
    int freeRoamSection = controller.curFreeRoamSection;

    while (_nextIndex < _contexts.Count && IsBeforePlaybackPosition(_contexts[_nextIndex], floor, freeRoamSection))
    {
      _nextIndex++;
    }

    return _nextIndex;
  }

  public int ResetToAndRebuildJudgments(scrController controller)
  {
    int nextIndex = ResetTo(controller);
    RebuildJudgments(controller, nextIndex);
    return nextIndex;
  }

  private void RebuildJudgments(scrController controller, int endIndex)
  {
    scrMarginTracker tracker = controller?.playerOne?.marginTracker;
    if (tracker == null)
      return;

    tracker.Reset();
    int hitMarginCount = tracker.hitMarginsCount?.Length ?? 0;
    for (int i = 0; i < endIndex; i++)
    {
      ReplayHitContext context = _contexts[i];
      HitMargin hitMargin = ResolveHitMargin(controller, context);
      int hitMarginIndex = (int)hitMargin;
      if (hitMarginIndex >= 0 && hitMarginIndex < hitMarginCount)
      {
        tracker.AddHit(hitMargin);
      }
    }
  }

  internal static HitMargin ResolveHitMargin(scrController controller, ReplayHitContext context)
  {
    return (HitMargin)context.ResolvedHitMargin;
  }

  public ReplayHitContext? PeekNext()
  {
    if (_nextIndex >= _contexts.Count)
      return null;
    return _contexts[_nextIndex];
  }

  public HitContextTickResult Tick(scrController controller)
  {
    if (controller == null || _contexts.Count == 0 || _nextIndex >= _contexts.Count)
    {
      return HitContextTickResult.None;
    }

    if (controller.currFloor == null || controller.playerOne == null)
    {
      return HitContextTickResult.None;
    }

    int played = 0;
    int ignoredFalseResults = 0;
    ReplayHitContext next = _contexts[_nextIndex];
    int positionComparison = ComparePlaybackPosition(
      controller.currFloor.seqID,
      controller.curFreeRoamSection,
      next.CurrentFloorID,
      next.CurFreeRoamSection
    );

    if (positionComparison > 0)
    {
      return HitContextTickResult.Failed(
        "mismatch floor="
          + controller.currFloor.seqID
          + ", expected="
          + next.CurrentFloorID
          + ", freeRoam="
          + controller.curFreeRoamSection
          + ", expectedFreeRoam="
          + next.CurFreeRoamSection
      );
    }
    if (positionComparison < 0)
      return HitContextTickResult.None;

    float angle = GetCurrentAngle(controller);
    while (
      controller.currFloor.seqID == next.CurrentFloorID
      && controller.curFreeRoamSection == next.CurFreeRoamSection
      && angle >= next.CurrAngle
    )
    {
      bool hitResult;
      try
      {
        hitResult = PlayHit(controller.playerOne, next, _recordedMargins[_nextIndex]);
      }
      catch (System.Exception exception)
      {
        return HitContextTickResult.Failed("hit_exception:" + exception.GetType().Name + ":" + exception.Message);
      }

      if (!hitResult)
      {
        ignoredFalseResults++;
      }

      played++;
      _nextIndex++;

      if (_nextIndex >= _contexts.Count)
      {
        break;
      }

      next = _contexts[_nextIndex];
      positionComparison = ComparePlaybackPosition(
        controller.currFloor.seqID,
        controller.curFreeRoamSection,
        next.CurrentFloorID,
        next.CurFreeRoamSection
      );

      if (positionComparison > 0)
      {
        return HitContextTickResult.Failed(
          "mismatch after hit floor="
            + controller.currFloor.seqID
            + ", expected="
            + next.CurrentFloorID
            + ", freeRoam="
            + controller.curFreeRoamSection
            + ", expectedFreeRoam="
            + next.CurFreeRoamSection
        );
      }
      if (positionComparison < 0)
        break;

      angle = GetCurrentAngle(controller);
    }

    return played > 0 ? HitContextTickResult.Played(played, ignoredFalseResults) : HitContextTickResult.None;
  }

  public bool ShouldBlockFreeroam(scrController controller)
  {
    if (controller == null || _nextIndex >= _contexts.Count)
      return false;

    ReplayHitContext next = _contexts[_nextIndex];
    if (next.CurFreeRoamSection != controller.curFreeRoamSection || ADOBase.lm == null)
      return false;

    List<scrFloor> sections = ADOBase.lm.listFreeroamStartTiles;
    return sections != null
      && sections.Count > 0
      && controller.curFreeRoamSection >= 0
      && controller.curFreeRoamSection < sections.Count;
  }

  private static bool PlayHit(scrPlayer player, ReplayHitContext hit, HitMargin? recordedMargin)
  {
    scrController controller = scrController.instance;
    if (player == null || controller == null || player.planetarySystem?.chosenPlanet?.currfloor == null)
      return false;
    if (
      controller.currFloor == null
      || controller.currFloor.seqID != hit.CurrentFloorID
      || player.planetarySystem.chosenPlanet.currfloor.seqID != hit.CurrentFloorID
      || controller.curFreeRoamSection != hit.CurFreeRoamSection
    )
      throw new System.InvalidOperationException("HitContext playback position changed before hit application.");

    bool previousRdcAuto = RDC.auto;
    try
    {
      player.consecMultipressCounter = 0;
      controller.multipressPenalty = false;
      player.failBar.overloadCounter = 0f;

      controller.noFailInfiniteMargin = hit.NoFailHit;

      double turns = ReplayHitAngles.TurnsBetween(
        player.planetarySystem.chosenPlanet.targetExitAngle,
        hit.TargetExitAngle
      );
      player.planetarySystem.chosenPlanet.SetTargetExitAngle(hit.TargetExitAngle + turns);
      player.midspinInfiniteMargin = hit.MidspinInfiniteMargin;
      player.failBar.overloadCounter = hit.OverloadCounter;
      player.planetarySystem.chosenPlanet.angle = hit.CachedAngle + turns;
      RDC.auto = hit.RDCAuto;

      player.responsive = true;

      if (hit.NoFailHit)
      {
        ReplaySessionService.AllowReplayMarkFailOnce();
        try
        {
          scrMissIndicator indicator = player.planetarySystem.chosenPlanet.MarkFail();
          if (indicator != null)
            indicator.BlinkForSeconds(3f);
        }
        finally
        {
          ReplaySessionService.SuppressReplayMarkFail();
        }
      }

      scrMisc.Vibrate(50L);
      if (!player.responsive)
      {
        return false;
      }

      if (ADOBase.isLevelEditor && ADOBase.controller.paused)
      {
        return false;
      }

      bool nextFloorAuto = hit.NextFloorAuto;
      player.planetarySystem.chosenPlanet.cachedAngle = player.planetarySystem.chosenPlanet.angle;

      player.planetarySystem.chosenPlanet.next.planetRenderer.ChangeFace(true);
      scrPlanet hitPlanet = player.planetarySystem.chosenPlanet;
      scrFloor hitFloor = hitPlanet.currfloor;
      if (hitFloor.holdLength > -1 && hitFloor.holdRenderer != null)
        hitFloor.holdRenderer.Hit();
      ReplayHitMarginOverride.Begin(recordedMargin);
      try
      {
        player.planetarySystem.chosenPlanet = AdofaiRuntimeCompatibility.SwitchChosen(
          player.planetarySystem.chosenPlanet
        );
      }
      finally
      {
        ReplayHitMarginOverride.End();
      }
      bool result = hitPlanet != player.planetarySystem.chosenPlanet;
      AdofaiRuntimeCompatibility.UpdateErrorMeter(controller, hitFloor, player, hitPlanet, nextFloorAuto);

      if (ADOBase.playerIsOnIntroScene)
      {
        return result;
      }

      bool shouldPulseCamera =
        player.planetarySystem.chosenPlanet.currfloor.holdLength == -1
        || (
          player.planetarySystem.chosenPlanet.currfloor.holdLength > -1
          && ADOBase.controller.lastCamPulseFloor < player.planetarySystem.chosenPlanet.currfloor.seqID
        );
      ADOBase.controller.lastCamPulseFloor = player.planetarySystem.chosenPlanet.currfloor.seqID;

      scrCamera camera = ADOBase.controller.camy;
      if (shouldPulseCamera)
      {
        camera.UpdateFollowCam();
      }

      if (camera.isPulsingOnHit && shouldPulseCamera)
      {
        camera.Pulse();
      }

      bool shouldHitAvatar = true;
      if (ADOBase.lm != null && ADOBase.controller.gameworld)
      {
        if (
          player.currFloor.midSpin
          || (player.currFloor.seqID > 0 && ADOBase.lm.listFloors[player.currFloor.seqID - 1].holdLength > -1)
        )
        {
          shouldHitAvatar = false;
        }

        if (
          player.currFloor.seqID > 1
          && ADOBase.lm.listFloors[player.currFloor.seqID - 1].midSpin
          && ADOBase.lm.listFloors[player.currFloor.seqID - 2].holdLength > -1
        )
        {
          shouldHitAvatar = false;
        }
      }

      if (shouldHitAvatar)
      {
        if (scnEditor.instance != null)
        {
          scnEditor.instance.OttoBlink();
        }

        if (VirtualAvatarCanvas.instance != null)
        {
          VirtualAvatarCanvas.instance.Hit(player.playerID);
        }
      }

      if (player.currFloor.midSpin)
      {
        player.midspinInfiniteMargin = true;
      }
      else
      {
        player.midspinInfiniteMargin = false;
      }

      player.planetarySystem.chosenPlanet.Update_RefreshAngles();
      return result;
    }
    finally
    {
      RDC.auto = previousRdcAuto;
      ReplaySessionService.SuppressReplayMarkFail();
    }
  }

  private static float GetCurrentAngle(scrController controller)
  {
    float angle = (float)(controller.chosenPlanet.angle - controller.chosenPlanet.targetExitAngle);
    if (!controller.playerOne.planetarySystem.isCW)
    {
      angle *= -1f;
    }

    return angle;
  }

  internal static int ComparePlaybackPosition(
    int currentFloor,
    int currentFreeRoamSection,
    int expectedFloor,
    int expectedFreeRoamSection
  )
  {
    int floorComparison = currentFloor.CompareTo(expectedFloor);
    return floorComparison != 0 ? floorComparison : currentFreeRoamSection.CompareTo(expectedFreeRoamSection);
  }

  internal static bool IsBeforePlaybackPosition(ReplayHitContext context, int floor, int freeRoamSection) =>
    context.CurrentFloorID < floor || (context.CurrentFloorID == floor && context.CurFreeRoamSection < freeRoamSection);
}

public readonly struct HitContextTickResult
{
  public readonly int PlayedCount;
  public readonly int IgnoredFalseResultCount;
  public readonly string ErrorMessage;

  public bool PlayedAny => PlayedCount > 0;
  public bool HasError => ErrorMessage != null;

  private HitContextTickResult(int playedCount, int ignoredFalseResultCount, string errorMessage)
  {
    PlayedCount = playedCount;
    IgnoredFalseResultCount = ignoredFalseResultCount;
    ErrorMessage = errorMessage;
  }

  public static HitContextTickResult None => new HitContextTickResult(0, 0, null);

  public static HitContextTickResult Played(int playedCount, int ignoredFalseResultCount) =>
    new HitContextTickResult(playedCount, ignoredFalseResultCount, null);

  public static HitContextTickResult Failed(string errorMessage) => new HitContextTickResult(0, 0, errorMessage);
}
