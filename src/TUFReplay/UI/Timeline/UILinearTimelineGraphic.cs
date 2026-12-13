using UnityEngine;
using UnityEngine.UI;

namespace TUFReplay.Unity.ReplayTimeline
{
  [RequireComponent(typeof(CanvasRenderer))]
  [AddComponentMenu("UI/TUFReplay/Linear Timeline Graphic")]
  public sealed class UILinearTimelineGraphic : MaskableGraphic
  {
    private float _meshFillWidth = float.NaN;

    [SerializeField, Range(0f, 1f)]
    private float progress = 84f / 228f;

    [SerializeField]
    private Color trackColor = new Color32(43, 45, 52, 210);

    [SerializeField]
    private Color progressStartColor = new Color32(187, 244, 81, 255);

    [SerializeField]
    private Color progressMiddleColor = new Color32(124, 207, 0, 255);

    [SerializeField]
    private Color progressEndColor = new Color32(94, 165, 0, 255);

    [SerializeField, Range(4, 32)]
    private int gradientSegments = 16;

    // Where the run ends (the clear or the death), 0 to 1. Past it the timeline holds what was
    // recorded after the run, until the editor return or retry: a dimmer rail, a plain fill, and a
    // mark at the run's end. 1 when nothing was recorded after the run.
    [SerializeField, Range(0f, 1f)]
    private float runEnd = 1f;

    [SerializeField]
    private Color afterRunTrackColor = new Color32(255, 255, 255, 9);

    [SerializeField]
    private Color afterRunProgressColor = new Color32(214, 222, 200, 150);

    [SerializeField]
    private Color runEndMarkColor = new Color32(250, 250, 250, 200);

    private const float RunEndMarkHalfWidth = 1f;
    private const float RunEndMarkOverhang = 4f;

    public float Progress
    {
      get => progress;
      set
      {
        float clamped = Mathf.Clamp01(value);
        if (Mathf.Approximately(progress, clamped))
          return;
        progress = clamped;
        float fillWidth = GetPixelAdjustedRect().width * progress;
        if (float.IsNaN(_meshFillWidth) || Mathf.Abs(fillWidth - _meshFillWidth) >= 0.5f)
          SetVerticesDirty();
      }
    }

    public float RunEnd
    {
      get => runEnd;
      set
      {
        float clamped = Mathf.Clamp01(value);
        if (Mathf.Approximately(runEnd, clamped))
          return;
        runEnd = clamped;
        SetVerticesDirty();
      }
    }

    public void Configure(Color background, Color start, Color middle, Color end)
    {
      trackColor = background;
      progressStartColor = start;
      progressMiddleColor = middle;
      progressEndColor = end;
      SetVerticesDirty();
    }

    protected override void OnPopulateMesh(VertexHelper vertexHelper)
    {
      vertexHelper.Clear();
      Rect rect = GetPixelAdjustedRect();
      _meshFillWidth = rect.width * progress;
      if (rect.width <= 0f || rect.height <= 0f)
        return;

      float split = runEnd < 1f ? rect.xMin + rect.width * runEnd : rect.xMax;
      bool afterRun = split < rect.xMax;
      AddBand(vertexHelper, rect, rect.xMin, split, roundLeft: true, roundRight: !afterRun, trackColor);
      if (afterRun)
        AddBand(vertexHelper, rect, split, rect.xMax, roundLeft: false, roundRight: true, afterRunTrackColor);

      float fillEnd = rect.xMin + rect.width * progress;
      if (fillEnd > rect.xMin)
      {
        float runFillEnd = Mathf.Min(fillEnd, split);
        AddBand(vertexHelper, rect, rect.xMin, runFillEnd, roundLeft: true, roundRight: fillEnd <= split, null);
        if (fillEnd > split)
          AddBand(vertexHelper, rect, split, fillEnd, roundLeft: false, roundRight: true, afterRunProgressColor);
      }

      if (afterRun)
        AddGradientQuad(
          vertexHelper,
          split - RunEndMarkHalfWidth,
          split + RunEndMarkHalfWidth,
          rect.yMin - RunEndMarkOverhang,
          rect.yMax + RunEndMarkOverhang,
          runEndMarkColor,
          runEndMarkColor
        );
    }

    // A stretch of the pill from x0 to x1, rounded where asked; in one color, or in the progress
    // gradient across the whole rail when color is null. Too short for its rounded ends, it is a dot.
    private void AddBand(
      VertexHelper vertexHelper,
      Rect rect,
      float x0,
      float x1,
      bool roundLeft,
      bool roundRight,
      Color? color
    )
    {
      float width = x1 - x0;
      if (width <= 0f)
        return;
      float radius = rect.height * 0.5f;
      float left = roundLeft ? x0 + radius : x0;
      float right = roundRight ? x1 - radius : x1;
      if (right < left)
      {
        float x = (x0 + x1) * 0.5f;
        AddCircle(
          vertexHelper,
          new Vector2(x, rect.center.y),
          Mathf.Min(radius, width * 0.5f),
          ColorAt(rect, x, color),
          16
        );
        return;
      }
      if (roundLeft)
        AddSemicircle(vertexHelper, new Vector2(left, rect.center.y), radius, ColorAt(rect, left, color), true, 8);
      if (roundRight)
        AddSemicircle(vertexHelper, new Vector2(right, rect.center.y), radius, ColorAt(rect, right, color), false, 8);
      int segments = color.HasValue ? 1 : Mathf.Max(1, gradientSegments);
      for (int index = 0; index < segments; index++)
      {
        float xa = Mathf.Lerp(left, right, index / (float)segments);
        float xb = Mathf.Lerp(left, right, (index + 1f) / segments);
        AddGradientQuad(vertexHelper, xa, xb, rect.yMin, rect.yMax, ColorAt(rect, xa, color), ColorAt(rect, xb, color));
      }
    }

    private Color ColorAt(Rect rect, float x, Color? color) => color ?? EvaluateGradient((x - rect.xMin) / rect.width);

    private Color EvaluateGradient(float normalized)
    {
      float t = Mathf.Clamp01(normalized);
      return t < 0.5f
        ? Color.Lerp(progressStartColor, progressMiddleColor, t * 2f)
        : Color.Lerp(progressMiddleColor, progressEndColor, (t - 0.5f) * 2f);
    }

    private static void AddGradientQuad(
      VertexHelper vertexHelper,
      float xMin,
      float xMax,
      float yMin,
      float yMax,
      Color32 left,
      Color32 right
    )
    {
      int start = vertexHelper.currentVertCount;
      vertexHelper.AddVert(new Vector2(xMin, yMin), left, Vector2.zero);
      vertexHelper.AddVert(new Vector2(xMin, yMax), left, Vector2.up);
      vertexHelper.AddVert(new Vector2(xMax, yMax), right, Vector2.one);
      vertexHelper.AddVert(new Vector2(xMax, yMin), right, Vector2.right);
      vertexHelper.AddTriangle(start, start + 1, start + 2);
      vertexHelper.AddTriangle(start, start + 2, start + 3);
    }

    private static void AddCircle(
      VertexHelper vertexHelper,
      Vector2 center,
      float radius,
      Color32 circleColor,
      int segments
    )
    {
      int centerIndex = vertexHelper.currentVertCount;
      vertexHelper.AddVert(center, circleColor, new Vector2(0.5f, 0.5f));
      for (int index = 0; index <= segments; index++)
      {
        float angle = Mathf.PI * 2f * index / segments;
        Vector2 direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
        vertexHelper.AddVert(center + direction * radius, circleColor, direction * 0.5f + Vector2.one * 0.5f);
        if (index > 0)
          vertexHelper.AddTriangle(centerIndex, centerIndex + index, centerIndex + index + 1);
      }
    }

    private static void AddSemicircle(
      VertexHelper vertexHelper,
      Vector2 center,
      float radius,
      Color32 semicircleColor,
      bool left,
      int segments
    )
    {
      int centerIndex = vertexHelper.currentVertCount;
      vertexHelper.AddVert(center, semicircleColor, new Vector2(0.5f, 0.5f));
      float startAngle = left ? Mathf.PI * 0.5f : -Mathf.PI * 0.5f;
      for (int index = 0; index <= segments; index++)
      {
        float angle = startAngle + Mathf.PI * index / segments;
        Vector2 direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
        vertexHelper.AddVert(center + direction * radius, semicircleColor, direction * 0.5f + Vector2.one * 0.5f);
        if (index > 0)
          vertexHelper.AddTriangle(centerIndex, centerIndex + index, centerIndex + index + 1);
      }
    }

#if UNITY_EDITOR
    protected override void OnValidate()
    {
      progress = Mathf.Clamp01(progress);
      gradientSegments = Mathf.Clamp(gradientSegments, 4, 32);
      base.OnValidate();
      SetVerticesDirty();
    }
#endif
  }
}
