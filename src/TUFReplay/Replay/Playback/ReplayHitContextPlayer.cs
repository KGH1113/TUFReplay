using System;
using System.Collections.Generic;
using TUFReplay.Activity.Models;
using TUFReplay.Replay.Sessions;
using TUFReplay.Shared.Compatibility;
using UnityEngine;

namespace TUFReplay.Replay.Playback;

public sealed class ReplayHitContextPlayer
{
  private readonly List<ReplayHitContext> _contexts;
  private readonly HitMargin?[] _recordedMargins;
  private readonly ReplayHitSequence<scrController> _hits;
  private readonly int _startTile;
  private readonly RunJudgmentSystem _judgmentSystem;

  public ReplayHitContextPlayer(List<ReplayHitContext> contexts, RunJudgmentSystem judgmentSystem)
    : this(contexts, judgmentSystem, 0) { }

  internal ReplayHitContextPlayer(List<ReplayHitContext> contexts, RunJudgmentSystem judgmentSystem, int startTile)
  {
    _startTile = startTile;
    _judgmentSystem = judgmentSystem;
    _contexts = contexts ?? new List<ReplayHitContext>();
    _recordedMargins = ResolveRecordedMargins(_contexts, judgmentSystem);
    _hits = new ReplayHitSequence<scrController>(
      _contexts.Count,
      TargetPosition,
      ReplayHitPosition.Current,
      (controller, i) => PlayHit(controller.playerOne, _contexts[i], _recordedMargins[i])
    );
  }

  private ReplayHitPosition TargetPosition(int index)
  {
    ReplayHitContext hit = _contexts[index];
    return new ReplayHitPosition(hit.CurrentFloorID, hit.CurFreeRoamSection, hit.CurrAngle);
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

  public int Count => _hits.Count;
  public int NextIndex => _hits.NextIndex;
  public bool Finished => _hits.Finished;

  public void Reset() => _hits.NextIndex = 0;

  // Every hit from the planet's floor on is still to play. A seek puts the planet on the floor the
  // song position gives by the floors' entry times; a hit there that was early, and so already done
  // by that position, plays at once instead of being passed over. Passed over, it left the planet
  // circling that floor for good, waiting for the next floor's hit. ADOFAI moves its hit clock by
  // the floor's length, so playing it a moment late shifts no later hit.
  public int ResetTo(scrController controller)
  {
    Reset();
    if (controller == null || controller.currFloor == null)
      return NextIndex;

    int floor = controller.currFloor.seqID;
    int freeRoamSection = controller.curFreeRoamSection;
    while (!Finished && IsBeforePlaybackPosition(_contexts[NextIndex], floor, freeRoamSection))
      _hits.NextIndex++;
    return NextIndex;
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
    // scnGame.Play sets this after Reset. A seek can restart from a different floor,
    // but the maximum possible accuracy still belongs to the original run.
    tracker.startSeqID = _startTile;
    bool modern = AdofaiRuntimeCompatibility.HasModernHitMargins;
    int hitMarginCount = tracker.hitMarginsCount?.Length ?? 0;
    for (int i = 0; i < endIndex; i++)
    {
      int hitMarginIndex = RecordedTimingJudgment.TrackerIndex(_contexts[i].ResolvedHitMargin, _judgmentSystem, modern);
      if (hitMarginIndex >= 0 && hitMarginIndex < hitMarginCount)
      {
        tracker.AddHit((HitMargin)hitMarginIndex);
      }
    }
  }

  internal static HitMargin ResolveHitMargin(scrController controller, ReplayHitContext context)
  {
    return (HitMargin)context.ResolvedHitMargin;
  }

  public ReplayHitContext? PeekNext() => Finished ? null : _contexts[NextIndex];

  public HitContextTickResult Tick(scrController controller)
  {
    if (controller == null || Finished || controller.currFloor == null || controller.playerOne == null)
      return HitContextTickResult.None;

    try
    {
      return _hits.Tick(controller);
    }
    catch (Exception exception)
    {
      return HitContextTickResult.Failed("hit_exception:" + exception.GetType().Name + ":" + exception.Message);
    }
  }

  public bool ShouldBlockFreeroam(scrController controller) =>
    !Finished && ShouldBlockFreeroam(controller, _contexts[NextIndex].CurFreeRoamSection);

  internal static bool ShouldBlockFreeroam(scrController controller, int nextSection)
  {
    if (controller == null || nextSection != controller.curFreeRoamSection || ADOBase.lm == null)
      return false;
    List<scrFloor> sections = ADOBase.lm.listFreeroamStartTiles;
    return sections != null
      && sections.Count > 0
      && controller.curFreeRoamSection >= 0
      && controller.curFreeRoamSection < sections.Count;
  }

  internal static bool PlayHit(
    scrPlayer player,
    ReplayHitContext hit,
    HitMargin? recordedMargin,
    Action<scrPlayer, bool> inputEffects = null
  )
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

      controller.noFailInfiniteMargin = hit.NoFailHit;

      double turns = ReplayHitAngles.TurnsBetween(
        player.planetarySystem.chosenPlanet.targetExitAngle,
        hit.TargetExitAngle
      );
      player.planetarySystem.chosenPlanet.SetTargetExitAngle(hit.TargetExitAngle + turns);
      player.midspinInfiniteMargin = hit.MidspinInfiniteMargin;
      if (player.failBar != null)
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
      inputEffects?.Invoke(player, hit.IsAuto);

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
