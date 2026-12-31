using System;
using ElementUI;
using ElementUI.Ugui;
using TMPro;
using TUFReplay.Unity.ReplayTimeline;
using UnityEngine;
using UnityEngine.UI;
using E = ElementUI.UI;

namespace TUFReplay.UI.Camera;

internal sealed class CameraSetupView : MonoBehaviour
{
  private static readonly Color White = new Color32(250, 250, 250, 255);
  private static readonly Color Muted = new Color32(161, 161, 170, 255);
  private static readonly Color Accent = new Color32(124, 207, 0, 255);
  private readonly System.Collections.Generic.List<(TMP_Text Text, string Key)> _labels = new();
  private bool _korean;
  private bool _cameraEnabled;
  private bool _revealed;
  private Texture _texture;
  private readonly CameraFrameView _preview = new CameraFrameView(fitCrop: true);
  private Rect _uv;
  private TMP_Text _previewHint;
  private TMP_Text _deviceName;
  private TMP_Text _error;
  private Toggle _cameraToggle;
  private Toggle _liveToggle;
  private Button _start;
  private Button _back;
  private Button _retry;
  private Button _reveal;
  private Action<bool> _changeCamera;
  private Action<bool> _changeLive;
  private Action _onStart;
  private Action _onWithoutCamera;
  private Action _onBack;
  private Action _onRetry;

  internal static CameraSetupView Create(RectTransform parent)
  {
    RectTransform rect = RectPeer.Child(parent, "CameraSetupRuntime");
    try
    {
      rect.gameObject.SetActive(false);
      rect.gameObject.AddComponent<CanvasGroup>();
      rect.gameObject.AddComponent<Image>().color = new Color(0, 0, 0, 0.68f);
      var modal = rect.gameObject.AddComponent<CameraSetupView>();
      modal._korean = I18n.IsKorean;
      UiHost.Mount(rect, ReplayUiFont.Backend, modal.Screen());
      return modal;
    }
    catch
    {
      Destroy(rect.gameObject);
      throw;
    }
  }

  // Offsets use ElementUI's screen coordinates: positive y goes down.
  private View Screen() =>
    E.ZStack(
      Surface(900, 540, new Color32(17, 20, 27, 255), 0.14f, 20),
      Label(828, 46, 27, White, "camera.title").Offset(0, -214),
      Label(828, 30, 16, Muted, "camera.once").Offset(0, -173),
      PreviewArea().Offset(-207, 16),
      Label(380, 30, 15, Muted, "", TextAlignmentOptions.Center, label => _deviceName = label).Offset(-207, 190),
      Label(290, 38, 19, White, "camera.enable").Offset(165, -114),
      Switch(toggle => _cameraToggle = toggle, value => _changeCamera?.Invoke(value)).Offset(385, -114),
      Label(290, 44, 17, White, "camera.live").Offset(165, -58),
      Switch(toggle => _liveToggle = toggle, value => _changeLive?.Invoke(value)).Offset(385, -58),
      Label(390, 168, 16, Muted, "camera.description", TextAlignmentOptions.TopLeft).Offset(215, 56),
      Label(
          390,
          74,
          14,
          new Color32(242, 184, 75, 255),
          "camera.failed",
          TextAlignmentOptions.Left,
          label => _error = label
        )
        .Offset(215, 176),
      ActionButton(100, 42, "camera.back", () => _onBack?.Invoke(), button => _back = button).Offset(-362, 230),
      ActionButton(210, 42, "camera.skip", () => _onWithoutCamera?.Invoke()).Offset(102, 230),
      ActionButton(184, 42, "camera.startRun", () => _onStart?.Invoke(), button => _start = button, primary: true)
        .Offset(320, 230)
    );

  private View PreviewArea() =>
    E.ZStack(
      Surface(414, 312, new Color32(8, 10, 15, 255), 0.08f, 12),
      _preview.Frame(414, 312),
      Label(360, 100, 19, Muted, "", TextAlignmentOptions.Center, label => _previewHint = label),
      ActionButton(414, 312, "camera.reveal", Reveal, button => _reveal = button, reveal: true),
      ActionButton(130, 36, "camera.reconnect", () => _onRetry?.Invoke(), button => _retry = button).Offset(0, 106)
    );

  private static View Surface(float width, float height, Color fill, float borderAlpha, float radius) =>
    new Widget(width, height, rect => AddSurface(rect, fill, borderAlpha, radius));

  private static UIRoundedPanelGraphic AddSurface(RectTransform rect, Color fill, float borderAlpha, float radius)
  {
    var graphic = rect.gameObject.AddComponent<UIRoundedPanelGraphic>();
    graphic.Configure(fill, new Color(1, 1, 1, borderAlpha), 1, radius);
    return graphic;
  }

  private View Label(
    float width,
    float height,
    float size,
    Color color,
    string key,
    TextAlignmentOptions alignment = TextAlignmentOptions.Left,
    Action<TMP_Text> mounted = null
  ) =>
    new Widget(
      width,
      height,
      rect =>
      {
        TMP_Text text = AddText(rect, size, color, key.Length == 0 ? "" : I18n.Get(key), alignment);
        if (key.Length != 0)
          _labels.Add((text, key));
        mounted?.Invoke(text);
      }
    );

  private static TMP_Text AddText(
    RectTransform rect,
    float size,
    Color color,
    string value,
    TextAlignmentOptions alignment
  )
  {
    var text = rect.gameObject.AddComponent<TextMeshProUGUI>();
    ReplayUiFont.Apply(text);
    text.fontSize = size;
    text.color = color;
    text.text = value;
    text.alignment = alignment;
    text.raycastTarget = false;
    text.textWrappingMode = TextWrappingModes.Normal;
    return text;
  }

  private View ActionButton(
    float width,
    float height,
    string label,
    Action clicked,
    Action<Button> mounted = null,
    bool primary = false,
    bool reveal = false
  )
  {
    View surface = Surface(width, height, primary ? Accent : new Color32(33, 37, 45, 255), primary ? 0 : 0.08f, 9);
    View caption = Label(
      width - (reveal ? 48 : 14),
      height - (reveal ? 48 : 0),
      reveal ? 20 : 15,
      primary ? new Color32(30, 48, 6, 255) : White,
      label,
      TextAlignmentOptions.Center
    );
    return E.Button(surface.Overlay(caption), clicked, ButtonStyle.Plain)
      .Configure<Button>(button =>
      {
        button.navigation = Navigation.defaultNavigation;
        button.targetGraphic = button.GetComponentInChildren<UIRoundedPanelGraphic>(true);
        mounted?.Invoke(button);
      });
  }

  private static View Switch(Action<Toggle> mounted, Action<bool> changed) =>
    new Widget(
      48,
      32,
      rect =>
      {
        var track = AddSurface(rect, Color.white, 0, 16);
        var toggle = rect.gameObject.AddComponent<Toggle>();
        toggle.targetGraphic = track;
        toggle.transition = Selectable.Transition.None;
        var thumb = RectPeer.Child(rect, "Thumb");
        thumb.anchorMin = thumb.anchorMax = thumb.pivot = new Vector2(0.5f, 0.5f);
        thumb.sizeDelta = new Vector2(26, 26);
        var circle = thumb.gameObject.AddComponent<UIFilledCircleGraphic>();
        circle.color = White;
        circle.raycastTarget = false;
        toggle.isOn = false;
        rect.gameObject.AddComponent<CameraToggleView>().Configure(toggle, track, thumb);
        toggle.onValueChanged.AddListener(value => changed(value));
        mounted(toggle);
      }
    );

  // These fixed-size controls retain TMP's original text boxes, UGUI selection
  // transitions and custom rounded meshes while ElementUI owns modal layout.
  private sealed class Widget : NativeView
  {
    private readonly Size _size;
    private readonly Action<RectTransform> _build;

    public Widget(float width, float height, Action<RectTransform> build)
    {
      _size = new Size(width, height);
      _build = build;
    }

    protected override void Build(RectTransform rect) => _build(rect);

    protected override Size PreferredSize(Proposal proposal) => _size;
  }

  internal void Show(
    bool canCancel,
    Action<bool> cameraChanged,
    Action<bool> liveChanged,
    Action start,
    Action without,
    Action cancel,
    Action retry
  )
  {
    _changeCamera = cameraChanged;
    _changeLive = liveChanged;
    _onStart = start;
    _onWithoutCamera = without;
    _onBack = cancel;
    _onRetry = retry;
    Conceal();
    _back.gameObject.SetActive(canCancel);
    gameObject.SetActive(true);
  }

  internal void SetState(
    bool enabled,
    bool liveVisible,
    bool ready,
    bool supported,
    string device,
    string error,
    Texture texture,
    bool mirror,
    Rect area,
    bool flipVertical
  )
  {
    if (_korean != I18n.IsKorean)
    {
      _korean = I18n.IsKorean;
      foreach (var label in _labels)
        label.Text.text = I18n.Get(label.Key);
    }
    _cameraToggle.SetIsOnWithoutNotify(enabled);
    _liveToggle.SetIsOnWithoutNotify(liveVisible);
    _cameraToggle.interactable = _liveToggle.interactable = _reveal.interactable = supported;
    _start.interactable = !enabled || ready;
    _deviceName.text = device ?? I18n.Get("camera.default");
    _cameraEnabled = enabled;
    _texture = enabled ? texture : null;
    if (!enabled)
      _revealed = false;
    _uv = new Rect(
      mirror ? area.x + area.width : area.x,
      flipVertical ? 1 - area.y : 1 - area.y - area.height,
      mirror ? -area.width : area.width,
      flipVertical ? -area.height : area.height
    );
    RefreshPreview();
    _previewHint.text = enabled ? I18n.Get("camera.preview") : I18n.Get("camera.off");
    _error.gameObject.SetActive(error != null);
    _retry.gameObject.SetActive(error != null);
  }

  internal void Hide()
  {
    Conceal();
    gameObject.SetActive(false);
  }

  private void Reveal()
  {
    if (!_cameraEnabled)
      return;
    _revealed = true;
    RefreshPreview();
  }

  private void Conceal()
  {
    _revealed = false;
    _texture = null;
    RefreshPreview();
  }

  private void RefreshPreview()
  {
    bool visible = _cameraEnabled && _revealed && _texture != null;
    _preview.Present(visible ? _texture : null, _uv);
    _reveal.gameObject.SetActive(_cameraEnabled && !_revealed);
    _previewHint.gameObject.SetActive(!_cameraEnabled || (_revealed && _texture == null));
  }
}
