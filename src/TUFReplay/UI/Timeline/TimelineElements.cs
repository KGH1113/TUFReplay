using System;
using ElementUI;
using ElementUI.Ugui;
using TMPro;
using TUFReplay.UI;
using UnityEngine;
using UnityEngine.UI;
using EUI = ElementUI.UI;

namespace TUFReplay.Unity.ReplayTimeline
{
  internal static class TimelineElements
  {
    internal static readonly State<bool> Korean = new(I18n.IsKorean);

    internal static string Localize(string key) => I18n.Get(key, Korean.Value);

    // The mesh and pointer coordinates used by the scrubber are local to a
    // centered RectTransform. ElementUI places its own peers from the top left.
    private sealed class GraphicView : NativeView
    {
      private readonly Size size;
      private readonly string name;
      private readonly Action<RectTransform> build;

      public GraphicView(string name, float width, float height, Action<RectTransform> build)
      {
        this.name = name;
        size = new Size(width, height);
        this.build = build;
      }

      protected override Size PreferredSize(Proposal proposal) => size;

      protected override void Build(RectTransform rect) => build(RectPeer.Child(rect, name));
    }

    public static View Graphic(string name, float width, float height, Action<RectTransform> build) =>
      new GraphicView(name, width, height, build);

    public static RectTransform Center(Transform parent, string name, float x, float y, float width, float height)
    {
      var child = new GameObject(name, typeof(RectTransform));
      child.layer = parent.gameObject.layer;
      var rect = (RectTransform)child.transform;
      rect.SetParent(parent, false);
      rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
      rect.sizeDelta = new Vector2(width, height);
      rect.anchoredPosition = new Vector2(x, y);
      return rect;
    }

    public static UIRoundedPanelGraphic AddPanel(
      RectTransform rect,
      Color fill,
      Color border,
      float stroke,
      float radius,
      bool hit = false
    )
    {
      UIRoundedPanelGraphic panel = rect.gameObject.AddComponent<UIRoundedPanelGraphic>();
      panel.Configure(fill, border, stroke, radius);
      panel.raycastTarget = hit;
      return panel;
    }

    public static View Panel(
      string name,
      float width,
      float height,
      Color fill,
      float radius,
      Color border = default,
      float stroke = 0f,
      bool hit = false
    ) => Graphic(name, width, height, rect => AddPanel(rect, fill, border, stroke, radius, hit));

    // The HUD uses fixed type boxes. TMP aligns the glyph baseline inside the exact
    // box even when a count grows past it; measuring the label would reflow the text.
    public static View Label(
      string value,
      float size,
      Color color,
      float width,
      float height,
      TextAlignmentOptions alignment,
      Func<string> text = null,
      Func<Color> ink = null
    ) => new FixedLabel(value, size, color, width, height, alignment, text, ink);

    private sealed class FixedLabel : NativeView
    {
      private readonly string initial;
      private readonly float fontSize;
      private readonly Color color;
      private readonly Size box;
      private readonly TextAlignmentOptions alignment;
      private readonly Func<string> value;
      private readonly Func<Color> ink;

      public FixedLabel(
        string initial,
        float fontSize,
        Color color,
        float width,
        float height,
        TextAlignmentOptions alignment,
        Func<string> value,
        Func<Color> ink
      )
      {
        this.initial = initial;
        this.fontSize = fontSize;
        this.color = color;
        box = new Size(width, height);
        this.alignment = alignment;
        this.value = value;
        this.ink = ink;
      }

      protected override Size PreferredSize(Proposal proposal) => box;

      protected override void Build(RectTransform rect)
      {
        var label = RectPeer.Child(rect, "Label").gameObject.AddComponent<TextMeshProUGUI>();
        ReplayUiFont.Apply(label);
        label.text = initial;
        label.fontSize = fontSize;
        label.fontStyle = FontStyles.Normal;
        label.color = color;
        label.alignment = alignment;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.overflowMode = TextOverflowModes.Overflow;
        label.raycastTarget = false;
        if (value != null)
          Follow(value, current => label.text = current);
        if (ink != null)
          Follow(ink, current => label.color = current);
      }
    }

    public static View Control(View surface, Action click, Action<Button> bind, ColorBlock colors)
    {
      return EUI.Button(surface, click, ButtonStyle.Plain)
        .Configure<Button>(button =>
        {
          button.targetGraphic = button.GetComponentInChildren<Graphic>(true);
          button.colors = colors;
          bind?.Invoke(button);
        });
    }

    public static ColorBlock Tint(Color normal, Color hover, Color pressed, Color disabled)
    {
      ColorBlock colors = ColorBlock.defaultColorBlock;
      colors.normalColor = colors.selectedColor = normal;
      colors.highlightedColor = hover;
      colors.pressedColor = pressed;
      colors.disabledColor = disabled;
      colors.fadeDuration = .12f;
      return colors;
    }

    public static readonly Color Ink = new Color32(229, 229, 229, 255);
    public static readonly Color Muted = new Color32(161, 161, 161, 255);
    public static readonly Color WarmWhite = new Color32(250, 250, 250, 255);
    public static readonly Color Accent = new Color32(124, 207, 0, 255);
    public static readonly Color PanelFill = new Color32(11, 15, 23, 242);
    public static readonly Color Hover = new Color(.92f, 1f, .78f, .075f);
    public static readonly Color Pressed = new Color(.75f, .96f, .52f, .12f);
    public static readonly ColorBlock AccentTint = Tint(
      Color.white,
      new Color32(232, 255, 208, 255),
      new Color32(200, 245, 139, 255),
      new Color32(100, 103, 112, 170)
    );
  }
}
