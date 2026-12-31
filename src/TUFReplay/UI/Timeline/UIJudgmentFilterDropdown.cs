using ElementUI;
using ElementUI.Ugui;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static TUFReplay.Unity.ReplayTimeline.TimelineElements;
using EUI = ElementUI.UI;

namespace TUFReplay.Unity.ReplayTimeline
{
  internal sealed class UIJudgmentFilterDropdown : MonoBehaviour, ICancelHandler
  {
    private const float ScreenMargin = 16f;
    private const float PanelGap = 6f;

    private sealed class Option
    {
      internal readonly ReplayJudgmentKind Kind;
      internal readonly string Label;
      internal readonly float X,
        Y,
        LabelWidth;
      internal readonly State<int> Count = new State<int>();
      internal Toggle Toggle;

      internal Option(ReplayJudgmentKind kind, string label, float x, float y, float width)
      {
        Kind = kind;
        Label = label;
        X = x;
        Y = y;
        LabelWidth = width;
      }
    }

    private readonly Option[] options =
    {
      new Option(ReplayJudgmentKind.EarlyPerfect, "judgment.EarlyPerfect", -142, 24, 76),
      new Option(ReplayJudgmentKind.Perfect, "judgment.Perfect", 0, 24, 45),
      new Option(ReplayJudgmentKind.LatePerfect, "judgment.LatePerfect", 142, 24, 73),
      new Option(ReplayJudgmentKind.TooEarly, "judgment.TooEarly", -118, -6, 53),
      new Option(ReplayJudgmentKind.Early, "judgment.Early", 0, -6, 31),
      new Option(ReplayJudgmentKind.Late, "judgment.Late", 118, -6, 31),
      new Option(ReplayJudgmentKind.Miss, "judgment.Miss", -64, -36, 31),
      new Option(ReplayJudgmentKind.Overload, "judgment.Overload", 64, -36, 53),
    };
    private readonly State<int> selectedCount = new State<int>();
    private readonly int[] totals = new int[9];
    private readonly Vector3[] corners = new Vector3[4];
    private RectTransform canvasRoot,
      popup,
      chevron,
      blocker;
    private Button openButton;
    private UIJudgmentMarkerGraphic markerGraphic;

    public RectTransform TriggerRect => (RectTransform)openButton.transform;

    internal View Trigger() =>
      Control(
        EUI.ZStack(
          Panel("JudgmentFilterButton", 140, 30, Color.white, 9, hit: true),
          Label("", 10, Ink, 72, 30, TextAlignmentOptions.Left, () => Localize("timeline.judgments")).Offset(x: -22),
          Panel("CountBadge", 20, 16, new Color32(124, 207, 0, 26), 8).Offset(x: 31),
          Label("", 10, Accent, 20, 16, TextAlignmentOptions.Center, () => selectedCount.Value.ToString())
            .Offset(x: 31),
          Graphic(
              "Chevron",
              16,
              16,
              rect =>
              {
                chevron = rect;
                rect.gameObject.AddComponent<UILucideChevronGraphic>().Configure(Muted, 2.1f);
              }
            )
            .Offset(x: 57)
        ),
        ToggleDropdown,
        b => openButton = b,
        Tint(new Color(1, 1, 1, .035f), Hover, Pressed, new Color(1, 1, 1, .02f))
      );

    internal void MountPopup(RectTransform root, UguiBackend backend, UIJudgmentMarkerGraphic markers)
    {
      canvasRoot = root;
      markerGraphic = markers;
      blocker = RectPeer.Child(root, "JudgmentDropdownBlocker");
      Image hit = blocker.gameObject.AddComponent<Image>();
      hit.color = Color.clear;
      var button = blocker.gameObject.AddComponent<Button>();
      button.targetGraphic = hit;
      button.transition = Selectable.Transition.None;
      button.onClick.AddListener(CloseDropdown);
      popup = Center(root, "JudgmentDropdown", 0, 0, 432, 140);
      var rows = new View[options.Length];
      for (int i = 0; i < rows.Length; i++)
        rows[i] = BuildOption(options[i]);
      UiHost.Mount(
        popup,
        backend,
        EUI.ZStack(
            Panel("Shadow", 436, 144, new Color(0, 0, 0, .32f), 16).Offset(y: 5),
            Panel("Background", 432, 140, new Color32(11, 15, 23, 250), 16, new Color32(255, 255, 255, 32), 1, true),
            Label("", 10, Muted, 396, 18, TextAlignmentOptions.Left, () => Localize("timeline.markers")).Offset(y: -55),
            EUI.ZStack(rows)
          )
          .Frame(width: 432, height: 140)
      );
      SetMarkers(null);
      CloseDropdown();
    }

    private View BuildOption(Option option)
    {
      Color accent = ReplayJudgmentPalette.GetColor(option.Kind);
      return EUI.ZStack(
          Graphic(
            "Option_" + option.Kind,
            132,
            26,
            rect =>
            {
              Image hit = rect.gameObject.AddComponent<Image>();
              hit.color = Color.clear;
              var toggle = rect.gameObject.AddComponent<Toggle>();
              toggle.navigation = new Navigation { mode = Navigation.Mode.None };
              RectTransform box = Center(rect, "Checkbox", -13 - option.LabelWidth / 2, 0, 16, 16);
              AddPanel(box, new Color32(255, 255, 255, 8), new Color32(255, 255, 255, 46), 1, 8, true);
              toggle.graphic = AddPanel(Center(box, "Selected", 0, 0, 8, 8), accent, Color.clear, 0, 4);
              toggle.targetGraphic = hit;
              ColorBlock colors = Tint(Color.clear, new Color(1, 1, 1, .07f), new Color(1, 1, 1, .12f), Color.clear);
              colors.fadeDuration = .1f;
              toggle.colors = colors;
              toggle.isOn = false;
              toggle.onValueChanged.AddListener(_ => RefreshFilter());
              option.Toggle = toggle;
            }
          ),
          Label("", 11, Ink, option.LabelWidth, 20, TextAlignmentOptions.Left, () => Localize(option.Label))
            .Offset(x: 2),
          Label("", 11, accent, 14, 20, TextAlignmentOptions.Left, () => option.Count.Value.ToString())
            .Offset(x: 14 + option.LabelWidth / 2)
        )
        .Opacity(() => option.Count.Value > 0 ? 1f : .38f)
        .Offset(option.X, -option.Y);
    }

    public void SetMarkers(ReplayJudgmentMarker[] markers)
    {
      markerGraphic.SetMarkers(markers);
      System.Array.Clear(totals, 0, totals.Length);
      if (markers != null)
        foreach (var marker in markers)
        {
          int index = (int)marker.judgment;
          if (index >= 0 && index < totals.Length)
            totals[index]++;
        }
      foreach (Option option in options)
      {
        int count = totals[(int)option.Kind];
        option.Count.Value = count;
        option.Toggle.interactable = count > 0;
        if (count == 0)
          option.Toggle.SetIsOnWithoutNotify(false);
      }
      RefreshFilter();
    }

    private void RefreshFilter()
    {
      int count = 0,
        mask = 0;
      foreach (Option option in options)
        if (option.Toggle.interactable && option.Toggle.isOn)
        {
          count++;
          mask |= 1 << (int)option.Kind;
        }
      selectedCount.Value = count;
      markerGraphic.VisibleMask = mask;
    }

    public void ResetSelection()
    {
      foreach (Option option in options)
        option.Toggle.SetIsOnWithoutNotify(false);
      RefreshFilter();
      CloseDropdown();
    }

    public void CloseDropdown()
    {
      popup.gameObject.SetActive(false);
      blocker.gameObject.SetActive(false);
      chevron.localRotation = Quaternion.identity;
    }

    private void ToggleDropdown()
    {
      if (popup.gameObject.activeSelf)
      {
        CloseDropdown();
        return;
      }
      blocker.gameObject.SetActive(true);
      popup.gameObject.SetActive(true);
      blocker.SetAsLastSibling();
      popup.SetAsLastSibling();
      PositionPopup();
      chevron.localRotation = Quaternion.Euler(0, 0, 180f);
    }

    private void OnDisable()
    {
      if (popup != null)
        CloseDropdown();
    }

    public void OnCancel(BaseEventData data)
    {
      if (popup.gameObject.activeSelf)
      {
        CloseDropdown();
        data.Use();
      }
    }

    private void PositionPopup()
    {
      Canvas.ForceUpdateCanvases();
      RectTransform buttonRect = openButton != null ? openButton.transform as RectTransform : null;
      if (buttonRect == null)
        return;

      buttonRect.GetWorldCorners(corners);
      Vector2 buttonBottomLeft = canvasRoot.InverseTransformPoint(corners[0]);
      Vector2 buttonTopLeft = canvasRoot.InverseTransformPoint(corners[1]);
      Vector2 buttonTopRight = canvasRoot.InverseTransformPoint(corners[2]);

      Rect canvasBounds = canvasRoot.rect;
      Vector2 size = popup.rect.size;
      float availableAbove = canvasBounds.yMax - ScreenMargin - buttonTopLeft.y - PanelGap;
      float availableBelow = buttonBottomLeft.y - PanelGap - (canvasBounds.yMin + ScreenMargin);
      bool openBelow = availableBelow >= size.y || availableBelow >= availableAbove;

      // Keep the popup attached to the trigger instead of to the movable panel's old left edge.
      float x = buttonTopRight.x - size.x * 0.5f;
      float y = openBelow ? buttonBottomLeft.y - PanelGap - size.y * 0.5f : buttonTopLeft.y + PanelGap + size.y * 0.5f;
      x = Mathf.Clamp(
        x,
        canvasBounds.xMin + ScreenMargin + size.x * 0.5f,
        canvasBounds.xMax - ScreenMargin - size.x * 0.5f
      );
      y = Mathf.Clamp(
        y,
        canvasBounds.yMin + ScreenMargin + size.y * 0.5f,
        canvasBounds.yMax - ScreenMargin - size.y * 0.5f
      );
      popup.anchoredPosition = new Vector2(x, y);
    }
  }
}
