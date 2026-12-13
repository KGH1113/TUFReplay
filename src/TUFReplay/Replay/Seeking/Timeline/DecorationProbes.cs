using System;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace TUFReplay.Replay.Seeking.Timeline;

internal static class DecorationProbes
{
  private static readonly AccessTools.FieldRef<scrDecoration, bool> RendererEnabled = TryField<scrDecoration, bool>(
    "rendererEnabled"
  );
  private static readonly AccessTools.FieldRef<scrVisualDecoration, MaskingType> MaskingTypeField = TryField<
    scrVisualDecoration,
    MaskingType
  >("maskingType");
  private static readonly AccessTools.FieldRef<scrVisualDecoration, TextureManager.CustomSprite> SpriteField = TryField<
    scrVisualDecoration,
    TextureManager.CustomSprite
  >("_sprite");

  // MoveDecorations changes the placement, visibility, depth, image and masking of its targets at
  // once; everything else is tweened. Effects that change none of these need no probe.
  internal static IProbeSnapshot CaptureMove(ffxMoveDecorationsPlus effect)
  {
    bool placement =
      ADOBase.customLevel != null && effect.movementTypeUsed && effect.movementType != DecPlacementType.LastPosition;
    bool any =
      placement
      || effect.visibleUsed
      || effect.depthUsed
      || effect.imageFilenameUsed
      || effect.originalSizeUsed
      || effect.cropPivotOffsetUsed
      || effect.smoothingUsed
      || effect.maskingTypeUsed
      || effect.maskingTargetUsed
      || effect.useMaskingDepthUsed
      || effect.maskingFrontDepthUsed
      || effect.maskingBackDepthUsed;
    scrDecorationManager manager = effect.decManager;
    if (!any || manager == null || effect.targetTags == null || RendererEnabled == null)
      return null;

    scrDecoration[] targets = manager.GetTaggedDecorations(effect.targetTags).ToArray();
    var states = new DecorationState[targets.Length];
    for (int i = 0; i < targets.Length; i++)
      states[i] = targets[i] != null ? DecorationState.Read(targets[i]) : default;
    return new TargetsSnapshot<scrDecoration, DecorationState>(targets, states, targets.Length, DecorationState.Apply);
  }

  internal static IProbeSnapshot CaptureText(ffxSetTextPlus effect)
  {
    scrDecorationManager manager = effect.decManager ?? ADOBase.controller?.decorationManager;
    if (manager == null || effect.targetTags == null)
      return null;
    scrTextDecoration[] targets = manager.GetTaggedDecorations<scrTextDecoration>(effect.targetTags).ToArray();
    var states = new TextState[targets.Length];
    for (int i = 0; i < targets.Length; i++)
      states[i] = new TextState(targets[i] != null && targets[i].text != null ? targets[i].text.text : null);
    return new TargetsSnapshot<scrTextDecoration, TextState>(targets, states, targets.Length, TextState.Apply);
  }

  private readonly struct TextState : IEquatable<TextState>
  {
    private readonly string _text;

    internal TextState(string text) => _text = text;

    public bool Equals(TextState other) => string.Equals(_text, other._text, StringComparison.Ordinal);

    public override bool Equals(object obj) => obj is TextState other && Equals(other);

    public override int GetHashCode() => _text?.GetHashCode() ?? 0;

    // SetText also starts a collider coroutine; the text alone is what shows.
    internal static void Apply(scrTextDecoration decoration, TextState state)
    {
      if (decoration.text != null)
        decoration.text.text = state._text;
    }
  }

  private readonly struct DecorationState : IEquatable<DecorationState>
  {
    private readonly DecPlacementType _placement;
    private readonly Vector2 _startPos;
    private readonly scrPlanet _followPlanet;
    private readonly bool _visible;

    // Visual decorations only; the others keep these at their defaults.
    private readonly bool _visual;
    private readonly int _sortingOrder;
    private readonly TextureManager.CustomSprite _sprite;
    private readonly Vector2 _textureScale;
    private readonly Vector2 _cropPivot;
    private readonly bool _smoothing;
    private readonly MaskingType _maskingType;
    private readonly string _maskingTarget;
    private readonly bool _maskCustomRange;
    private readonly int _maskFront;
    private readonly int _maskBack;

    private DecorationState(scrDecoration decoration)
    {
      _placement = decoration.placementType;
      _startPos = decoration.startPos;
      _followPlanet = decoration.followPlanet;
      _visible = RendererEnabled(decoration);
      _textureScale = decoration.textureScaleMultiplier;
      _cropPivot = decoration.croppedPivotOffset;
      var visual = decoration as scrVisualDecoration;
      _visual = visual != null && !decoration.syncFloorDepth;
      _sortingOrder = _visual && visual.spriteRenderer != null ? visual.spriteRenderer.sortingOrder : 0;
      _sprite = visual != null && SpriteField != null ? SpriteField(visual) : null;
      _smoothing = visual != null && visual.smoothing;
      _maskingType = visual != null && MaskingTypeField != null ? MaskingTypeField(visual) : default;
      _maskingTarget = visual != null && visual.spriteAlphaMask != null ? visual.spriteAlphaMask.targetTag : null;
      SpriteMask mask = visual != null ? visual.spriteMask : null;
      _maskCustomRange = mask != null && mask.isCustomRangeActive;
      _maskFront = mask != null ? mask.frontSortingOrder : 0;
      _maskBack = mask != null ? mask.backSortingOrder : 0;
    }

    internal static DecorationState Read(scrDecoration decoration) => new DecorationState(decoration);

    public bool Equals(DecorationState other) =>
      _placement == other._placement
      && _startPos == other._startPos
      && ReferenceEquals(_followPlanet, other._followPlanet)
      && _visible == other._visible
      && _visual == other._visual
      && _sortingOrder == other._sortingOrder
      && ReferenceEquals(_sprite, other._sprite)
      && _textureScale == other._textureScale
      && _cropPivot == other._cropPivot
      && _smoothing == other._smoothing
      && _maskingType == other._maskingType
      && string.Equals(_maskingTarget, other._maskingTarget, StringComparison.Ordinal)
      && _maskCustomRange == other._maskCustomRange
      && _maskFront == other._maskFront
      && _maskBack == other._maskBack;

    public override bool Equals(object obj) => obj is DecorationState other && Equals(other);

    public override int GetHashCode() => _sortingOrder ^ (int)_placement;

    // Calls ADOFAI's setters only for what differs, since some of them rebuild materials.
    internal static void Apply(scrDecoration decoration, DecorationState state)
    {
      decoration.placementType = state._placement;
      decoration.startPos = state._startPos;
      decoration.followPlanet = state._followPlanet;
      if (RendererEnabled(decoration) != state._visible)
        decoration.SetVisible(state._visible);
      decoration.textureScaleMultiplier = state._textureScale;

      if (!(decoration is scrVisualDecoration visual))
        return;
      if (state._visual && visual.spriteRenderer != null && visual.spriteRenderer.sortingOrder != state._sortingOrder)
        visual.SetDepth(-state._sortingOrder);
      if (SpriteField != null && !ReferenceEquals(SpriteField(visual), state._sprite))
        visual.SetSprite(state._sprite);
      if (visual.smoothing != state._smoothing)
      {
        visual.smoothing = state._smoothing;
        visual.SetSprite(null, sameSprite: true);
      }
      if (visual.croppedPivotOffset != state._cropPivot)
      {
        visual.croppedPivotOffset = state._cropPivot;
        visual.SetPosition(visual.pivotPosVec, visual.pivotOffsetVec);
      }
      if (MaskingTypeField != null && MaskingTypeField(visual) != state._maskingType)
        visual.SetMaskingType(state._maskingType);
      if (
        visual.spriteAlphaMask != null
        && !string.Equals(visual.spriteAlphaMask.targetTag, state._maskingTarget, StringComparison.Ordinal)
      )
        visual.SetMaskingTarget(state._maskingTarget);
      SpriteMask mask = visual.spriteMask;
      if (mask != null)
      {
        mask.isCustomRangeActive = state._maskCustomRange;
        mask.frontSortingOrder = state._maskFront;
        mask.backSortingOrder = state._maskBack;
      }
    }
  }

  private static AccessTools.FieldRef<TOwner, TField> TryField<TOwner, TField>(string name)
  {
    try
    {
      return AccessTools.FieldRefAccess<TOwner, TField>(name);
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("DecorationProbes " + typeof(TOwner).Name + "." + name, exception);
      return null;
    }
  }
}
