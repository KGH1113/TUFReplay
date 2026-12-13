using System;
using ElementUI;
using ElementUI.Ugui;
using TMPro;
using TUFReplay.UI;
using TUFReplay.Unity.ReplayTimeline;
using UnityEngine;
using UnityEngine.UI;

namespace TUFReplay.Unity.Notifications;

internal sealed class NotificationContents : ComponentView
{
  private static readonly Color Warning = new Color32(242, 184, 75, 255);
  private static readonly Color Accent = new Color32(124, 207, 0, 255);
  private static readonly Color AccentEdge = new Color32(187, 244, 81, 255);

  internal readonly State<bool> ShowAction = new(false);
  internal readonly State<bool> ShowProgress = new(false);
  internal readonly State<Insets> MessageInsets = new(new Insets(48, 16, 18, 16));
  internal readonly State<float> ActionWidth = new(148);
  internal TMP_Text Title { get; private set; }
  internal TMP_Text Message { get; private set; }
  internal TMP_Text ActionLabel { get; private set; }
  internal TMP_Text Glyph { get; private set; }
  internal UIRoundedPanelGraphic Badge { get; private set; }
  internal Image ProgressFill { get; private set; }
  internal Action Dismiss;
  internal Action InvokeAction;

  public override View Body
  {
    get
    {
      View panel = Surface("Panel", new Color32(11, 15, 23, 242), new Color32(255, 255, 255, 32), 15, true);
      View shadow = Surface("AmbientShadow", new Color(0f, 0f, 0f, 0.24f), Color.clear, 16)
        .Padding(new Insets(-3, -3, -7, -3));
      View badge = new Part(
        "WarningBadge",
        rect => Badge = AddSurface(rect, new Color32(242, 184, 75, 36), new Color32(242, 184, 75, 85), 8, false)
      )
        .Overlay(
          Label(
              "Glyph",
              15,
              Warning,
              TextAlignmentOptions.Center,
              text =>
              {
                text.text = "!";
                Glyph = text;
              }
            )
            .Padding(new Insets(-1, 0, 0, 0))
        )
        .Frame(26, 26)
        .Padding(new Insets(14, 16, 0, 0));
      View title = Label(
          "TitleText",
          17,
          new Color32(250, 250, 250, 255),
          TextAlignmentOptions.MidlineLeft,
          text => Title = text
        )
        .Frame(height: 26)
        .Padding(new Insets(14, 52, 0, 44));
      View message = Label(
          "MessageText",
          13,
          new Color32(161, 161, 161, 255),
          TextAlignmentOptions.TopLeft,
          text =>
          {
            text.textWrappingMode = TextWrappingModes.Normal;
            Message = text;
          }
        )
        .Padding(() => MessageInsets.Value);
      View dismiss = Control("DismissButton", true)
        .Overlay(
          new Part(
            "DismissGlyph",
            rect =>
              RectPeer
                .Child(rect, "Icon")
                .gameObject.AddComponent<UICloseGraphic>()
                .Configure(new Color32(168, 172, 182, 235), 1.5f, 3f)
          ).Frame(11, 11)
        )
        .Frame(28, 28)
        .Padding(new Insets(8, 0, 0, 8));
      View action = Control("ActionButton", false)
        .Overlay(
          Label("Label", 12, new Color32(53, 83, 14, 255), TextAlignmentOptions.Center, text => ActionLabel = text)
            .Padding(new Insets(-1, 10, 0, 10))
        )
        .Frame(width: () => ActionWidth.Value, height: () => 30f)
        .Padding(new Insets(0, 0, 14, 14))
        .Hidden(() => !ShowAction.Value);
      View progress = new Part(
        "ProgressTrack",
        rect =>
        {
          Image track = rect.gameObject.AddComponent<Image>();
          track.raycastTarget = false;
          track.color = new Color(1f, 1f, 1f, 0.075f);
        }
      )
        .Overlay(
          new Part(
            "ProgressFill",
            rect =>
            {
              ProgressFill = rect.gameObject.AddComponent<Image>();
              ProgressFill.raycastTarget = false;
              ProgressFill.color = Warning;
              ProgressFill.type = Image.Type.Filled;
              ProgressFill.fillMethod = Image.FillMethod.Horizontal;
              ProgressFill.fillOrigin = 0;
            }
          )
        )
        .Frame(height: 2)
        .Padding(new Insets(0, 14, 8, 14))
        .Hidden(() => !ShowProgress.Value);
      return panel
        .Overlay(shadow)
        .Overlay(badge, Alignment.TopLeading)
        .Overlay(title, Alignment.TopLeading)
        .Overlay(message, Alignment.TopLeading)
        .Overlay(dismiss, Alignment.TopTrailing)
        .Overlay(action, Alignment.BottomTrailing)
        .Overlay(progress, Alignment.Bottom);
    }
  }

  // A warning shows a yellow "!" and a yellow countdown line; progress shows a green badge and
  // fills the line with the progress.
  internal void SetTone(bool progress)
  {
    Color tone = progress ? Accent : Warning;
    if (Glyph != null)
    {
      Glyph.text = progress ? "i" : "!";
      Glyph.color = tone;
    }
    if (Badge != null)
    {
      Badge.Configure(
        new Color(tone.r, tone.g, tone.b, 36f / 255f),
        new Color(tone.r, tone.g, tone.b, 85f / 255f),
        1f,
        8
      );
    }
    if (ProgressFill != null)
      ProgressFill.color = tone;
  }

  private static View Label(
    string name,
    float size,
    Color color,
    TextAlignmentOptions alignment,
    Action<TMP_Text> bind
  ) =>
    new Part(
      name,
      rect =>
      {
        var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
        ReplayUiFont.Apply(text);
        text.fontSize = size;
        text.fontStyle = FontStyles.Normal;
        text.alignment = alignment;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Overflow;
        text.color = color;
        text.raycastTarget = false;
        bind(text);
      }
    );

  private static View Surface(string name, Color fill, Color border, float radius, bool interactive = false) =>
    new Part(name, rect => AddSurface(rect, fill, border, radius, interactive));

  private static UIRoundedPanelGraphic AddSurface(
    RectTransform rect,
    Color fill,
    Color border,
    float radius,
    bool interactive
  )
  {
    var panel = rect.gameObject.AddComponent<UIRoundedPanelGraphic>();
    panel.Configure(fill, border, border.a > 0f ? 1f : 0f, radius);
    panel.raycastTarget = interactive;
    return panel;
  }

  private View Control(string name, bool dismiss)
  {
    View surface = Surface(
        name,
        dismiss ? Color.white : Accent,
        dismiss ? Color.clear : AccentEdge,
        dismiss ? 9 : 8,
        true
      )
      .Frame(maxWidth: float.PositiveInfinity, maxHeight: float.PositiveInfinity);

    return ElementUI
      .UI.Button(surface, dismiss ? Dismiss : InvokeAction, ButtonStyle.Plain)
      .Configure<Button>(button =>
      {
        button.targetGraphic = button.GetComponentInChildren<UIRoundedPanelGraphic>(true);
        ColorBlock colors = button.colors;
        colors.normalColor = dismiss ? new Color(1f, 1f, 1f, 0.035f) : Color.white;
        colors.highlightedColor = dismiss ? new Color(1f, 1f, 1f, 0.10f) : new Color(1.08f, 1.08f, 1.08f, 1f);
        colors.pressedColor = dismiss ? new Color(1f, 1f, 1f, 0.16f) : new Color(0.82f, 0.82f, 0.82f, 1f);
        colors.selectedColor = colors.normalColor;
        colors.disabledColor = new Color(1f, 1f, 1f, dismiss ? 0.02f : 0.35f);
        colors.fadeDuration = 0.08f;
        button.colors = colors;
      });
  }

  // ElementUI owns the frames. These leaves retain the panel mesh, TMP alignment,
  // and Selectable colour transitions used by the in-game notification.
  private sealed class Part : NativeView
  {
    private readonly Action<RectTransform> build;
    private readonly string name;

    public Part(string name, Action<RectTransform> build)
    {
      this.name = name;
      this.build = build;
    }

    public override string Kind => name;

    protected override void Build(RectTransform rect) => build(rect);

    protected override Size PreferredSize(Proposal proposal) => new(Finite(proposal.Width), Finite(proposal.Height));

    private static float Finite(float value) => float.IsNaN(value) || float.IsInfinity(value) ? 0f : value;
  }
}
