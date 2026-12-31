using System;
using System.Globalization;
using ElementUI;
using ElementUI.Ugui;
using TMPro;
using TUFReplay.UI;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using static TUFReplay.Unity.ReplayTimeline.TimelineElements;
using EUI = ElementUI.UI;

namespace TUFReplay.Unity.ReplayTimeline
{
  internal sealed class ReplayTimelineView : MonoBehaviour
  {
    private readonly State<string> elapsed = new State<string>("01:24");
    private readonly State<string> duration = new State<string>("03:48");
    private readonly State<bool> playing = new State<bool>(true);
    private UnityAction togglePlayback;
    private UnityAction<int> seekRelative;
    private Button play,
      backward,
      forward,
      dockButton;
    private UIFilledCircleGraphic dot;
    private UIPlayPauseGraphic playGlyph;
    private UILinearTimelineGraphic track;
    private UIJudgmentMarkerGraphic markers;
    private RectTransform playhead;
    private UITimelineSeekInput scrub;
    private UIFloatingPanelDockController dock;
    private UIJudgmentFilterDropdown filter;

    public static ReplayTimelineView Create(RectTransform parent)
    {
      RectTransform root = RectPeer.Child(parent, "ReplayTimelineRuntime");
      // Bind the entire screen before Unity dispatches OnEnable to the input handlers.
      root.gameObject.SetActive(false);
      var view = root.gameObject.AddComponent<ReplayTimelineView>();
      view.Build(root);
      return view;
    }

    private void Build(RectTransform root)
    {
      var backend = ReplayUiFont.Backend;
      RectTransform floatingPanel = Center(root, "FloatingPanel", 0, -158, 432, 132);
      filter = root.gameObject.AddComponent<UIJudgmentFilterDropdown>();
      UiHost.Mount(
        floatingPanel,
        backend,
        EUI.ZStack(
            Panel("AmbientShadow", 438, 138, new Color(0, 0, 0, .08f), 22).Offset(y: 7),
            Panel("PanelShadow", 432, 132, new Color(0, 0, 0, .16f), 20).Offset(y: 4),
            Panel("PanelBackground", 432, 132, PanelFill, 20, new Color32(255, 255, 255, 20), .75f, true),
            Panel("TopHighlight", 388, 1, new Color32(255, 255, 255, 28), .5f).Offset(y: -63),
            Label("", 14, WarmWhite, 54, 20, TextAlignmentOptions.Left, () => elapsed.Value).Offset(-166, -43),
            Graphic("StatusDot", 6, 6, rect => dot = Circle(rect, Accent)).Offset(-31, -43),
            Label(
                "",
                10,
                Ink,
                62,
                18,
                TextAlignmentOptions.Left,
                () => playing.Value ? Localize("timeline.playing") : Localize("timeline.paused"),
                () => playing.Value ? Ink : Muted
              )
              .Offset(9, -43),
            Label("", 14, Muted, 54, 20, TextAlignmentOptions.Right, () => duration.Value).Offset(166, -43),
            Graphic("TimelineHitArea", 388, 28, BuildScrubber).Offset(y: -13),
            SeekButton("timeline.back", -5, b => backward = b).Offset(-170, 32),
            PlayButton().Offset(-122, 32),
            SeekButton("timeline.forward", 5, b => forward = b).Offset(-74, 32),
            filter.Trigger().Offset(74, 32),
            DockButton().Offset(190, 32)
          )
          .Frame(width: 432, height: 132)
      );

      var drag = floatingPanel.gameObject.AddComponent<UIFloatingPanelDragHandle>();
      drag.Configure(
        floatingPanel,
        new[]
        {
          (RectTransform)backward.transform,
          (RectTransform)play.transform,
          (RectTransform)forward.transform,
          (RectTransform)scrub.transform,
          filter.TriggerRect,
          (RectTransform)dockButton.transform,
        },
        16
      );
      RectTransform edge = Center(root, "DockTabProximityArea", 306, -62, 28, 96);
      AddPanel(edge, Color.clear, Color.clear, 0, 0, true);
      var proximity = edge.gameObject.AddComponent<UIDockTabProximityTrigger>();
      RectTransform tab = Center(root, "DockTab", 339, -62, 36, 42);
      var tabGroup = tab.gameObject.AddComponent<CanvasGroup>();
      var hover = tab.gameObject.AddComponent<UIDockTabProximityTrigger>();
      UiHost.Mount(
        tab,
        backend,
        Control(
          Graphic(
            "DockTabBody",
            36,
            42,
            rect =>
            {
              var panel = AddPanel(rect, PanelFill, new Color32(255, 255, 255, 32), 1, 14, true);
              panel.ConfigureCorners(true, false, false, true);
              RectTransform icon = Center(rect, "Icon", 0, 0, 18, 18);
              icon.localRotation = Quaternion.Euler(0, 0, -90);
              icon.gameObject.AddComponent<UILucideChevronGraphic>().Configure(Muted, 2.1f);
            }
          ),
          () => dock.RequestExpand(),
          null,
          AccentTint
        )
      );
      dock = root.gameObject.AddComponent<UIFloatingPanelDockController>();
      dock.Configure(root, floatingPanel, drag, dockButton, tab, tabGroup, edge, proximity, hover);
      dock.BindDockRequest(filter.ResetSelection);
      filter.MountPopup(root, backend, markers);
      SetPlaying(true);
      SetProgress(84f / 228f);
    }

    private View SeekButton(string title, int seconds, Action<Button> bind)
    {
      return Control(
        EUI.ZStack(
          Panel("SeekButton", 40, 30, Color.white, 8, hit: true),
          Label("", 10, Ink, 40, 30, TextAlignmentOptions.Center, () => Localize(title))
        ),
        () => seekRelative?.Invoke(seconds),
        bind,
        Tint(new Color(1, 1, 1, .025f), Hover, Pressed, new Color(1, 1, 1, .015f))
      );
    }

    private View PlayButton() =>
      Control(
        Graphic(
          "PlayButton",
          36,
          36,
          rect =>
          {
            playGlyph = rect.gameObject.AddComponent<UIPlayPauseGraphic>();
            playGlyph.Configure(Accent, new Color32(53, 83, 14, 255));
          }
        ),
        () => togglePlayback?.Invoke(),
        b => play = b,
        AccentTint
      );

    private View DockButton()
    {
      return Control(
        Graphic(
          "DockButton",
          30,
          30,
          rect =>
          {
            AddPanel(rect, Color.white, Color.clear, 0, 15, true);
            var icon = Center(rect, "Icon", 0, 0, 10, 10).gameObject.AddComponent<UICloseGraphic>();
            icon.Configure(new Color32(161, 161, 161, 220), 1.8f, 3.2f);
          }
        ),
        () => dock.Dock(),
        b => dockButton = b,
        Tint(Color.clear, new Color(1, 1, 1, .075f), Pressed, Color.clear)
      );
    }

    private void BuildScrubber(RectTransform rect)
    {
      rect.gameObject.AddComponent<Image>().color = Color.clear;
      scrub = rect.gameObject.AddComponent<UITimelineSeekInput>();
      scrub.Configure(rect);
      markers = Center(rect, "JudgmentMarkers", 0, 1, 388, 26).gameObject.AddComponent<UIJudgmentMarkerGraphic>();
      markers.Configure(2, 8, 8);
      RectTransform rail = Center(rect, "LinearTimeline", 0, -1, 388, 10);
      track = rail.gameObject.AddComponent<UILinearTimelineGraphic>();
      track.Configure(
        new Color32(255, 255, 255, 20),
        new Color32(187, 244, 81, 255),
        Accent,
        new Color32(94, 165, 0, 255)
      );
      track.raycastTarget = false;
      playhead = Center(rail, "Playhead", 0, 0, 16, 16);
      Circle(playhead, new Color(Accent.r, Accent.g, Accent.b, .28f));
      Circle(Center(playhead, "Core", 0, 0, 10, 10), WarmWhite);
    }

    private static UIFilledCircleGraphic Circle(RectTransform rect, Color color)
    {
      var circle = rect.gameObject.AddComponent<UIFilledCircleGraphic>();
      circle.color = color;
      circle.raycastTarget = false;
      return circle;
    }

    public void SetProgress(float value)
    {
      float position = Mathf.Clamp01(value);
      track.Progress = position;
      playhead.anchorMin = playhead.anchorMax = new Vector2(position, .5f);
      playhead.anchoredPosition = Vector2.zero;
    }

    // Where the run ends on the rail, 0 to 1; 1 when nothing was recorded after it.
    public void SetRunEnd(float value) => track.RunEnd = value;

    public void SetTime(double current, double total)
    {
      elapsed.Value = FormatTime(current);
      duration.Value = FormatTime(total);
    }

    private static string FormatTime(double time)
    {
      long seconds = Math.Max(0L, (long)Math.Floor(time));
      return string.Format(CultureInfo.CurrentCulture, "{0:00}:{1:00}", seconds / 60L, seconds % 60L);
    }

    public void SetPlaying(bool value)
    {
      playing.Value = value;
      playGlyph.SetPlaying(value);
      dot.color = value ? Accent : Muted;
    }

    public void SetPlaybackControlInteractable(bool value) => play.interactable = value;

    public void SetSeekControlsInteractable(bool value)
    {
      backward.interactable = forward.interactable = value;
      scrub.SetInteractable(value);
    }

    public void BindTogglePlayback(UnityAction action) => togglePlayback = action;

    public void BindSeekRelative(UnityAction<int> action) => seekRelative = action;

    public void BindScrub(
      UnityAction begin,
      UnityAction<float> preview,
      UnityAction<float> commit,
      UnityAction cancel
    ) => scrub.Bind(begin, preview, commit, cancel);

    public void BindExpandDocked(UnityAction action) => dock.BindExpandRequest(action);

    public void SetJudgmentMarkers(ReplayJudgmentMarker[] values) => filter.SetMarkers(values);

    public void ResetJudgmentFilter() => filter.ResetSelection();

    public void CloseJudgmentDropdown() => filter.CloseDropdown();

    public void ResetPlacementDocked(Rect controls, bool hasControls) => dock.ResetDocked(controls, hasControls);

    public void UpdatePlacementReference(Rect controls, bool hasControls) =>
      dock.UpdatePlacementReference(controls, hasControls);

    public void ExpandDockedToDefault() => dock.ExpandToDefault();
  }
}
