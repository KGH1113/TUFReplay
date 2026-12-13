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

  internal static CameraSetupView Create(RectTransform parent, bool korean)
  {
    RectTransform rect = RectPeer.Child(parent, "CameraSetupRuntime");
    try
    {
      rect.gameObject.SetActive(false);
      rect.gameObject.AddComponent<CanvasGroup>();
      rect.gameObject.AddComponent<Image>().color = new Color(0, 0, 0, 0.68f);
      var modal = rect.gameObject.AddComponent<CameraSetupView>();
      modal._korean = korean;
      UiHost.Mount(rect, ReplayUiFont.Backend, modal.Screen());
      return modal;
    }
    catch
    {
      Destroy(rect.gameObject);
      throw;
    }
  }

  private string Local(string en, string ko) => _korean ? ko : en;

  // Offsets use ElementUI's screen coordinates: positive y goes down.
  private View Screen() =>
    E.ZStack(
      Surface(900, 540, new Color32(17, 20, 27, 255), 0.14f, 20),
      Label(828, 46, 27, White, Local("Check your camera before playing", "플레이 전에 카메라를 확인해요"))
        .Offset(0, -214),
      Label(
          828,
          30,
          16,
          Muted,
          Local("You’ll see this once each time you open the game.", "게임을 실행한 뒤 첫 플레이에서만 확인해요.")
        )
        .Offset(0, -173),
      PreviewArea().Offset(-207, 16),
      Label(380, 30, 15, Muted, "", TextAlignmentOptions.Center, label => _deviceName = label).Offset(-207, 190),
      Label(290, 38, 19, White, Local("Camera on", "카메라 켜기")).Offset(165, -114),
      Switch(toggle => _cameraToggle = toggle, value => _changeCamera?.Invoke(value)).Offset(385, -114),
      Label(290, 44, 17, White, Local("Show live camera while playing", "플레이 중 실시간으로 표시")).Offset(165, -58),
      Switch(toggle => _liveToggle = toggle, value => _changeLive?.Invoke(value)).Offset(385, -58),
      Label(
          390,
          168,
          16,
          Muted,
          Local(
            "When on, your camera stays active while the game is open. Video is saved only during runs and plays with your replay.\n\nDrag the camera in the game to move or resize it.",
            "카메라를 켜면 게임이 열린 동안 계속 읽어요. 영상은 플레이 중에만 저장하고, 리플레이에서 함께 재생해요.\n\n위치와 크기는 게임 안에서 드래그해 조절할 수 있어요."
          ),
          TextAlignmentOptions.TopLeft
        )
        .Offset(215, 56),
      Label(
          390,
          74,
          14,
          new Color32(242, 184, 75, 255),
          Local(
            "The camera could not start. Check permission and the connection, then reconnect. You can also start without a camera.",
            "카메라를 읽지 못했어요. 접근 권한과 연결을 확인한 뒤 다시 연결해 주세요. 카메라 없이도 플레이할 수 있어요."
          ),
          TextAlignmentOptions.Left,
          label => _error = label
        )
        .Offset(215, 176),
      ActionButton(100, 42, Local("Back", "돌아가기"), () => _onBack?.Invoke(), button => _back = button)
        .Offset(-362, 230),
      ActionButton(210, 42, Local("Start without camera", "카메라 없이 시작"), () => _onWithoutCamera?.Invoke())
        .Offset(102, 230),
      ActionButton(
          184,
          42,
          Local("Start run", "플레이 시작"),
          () => _onStart?.Invoke(),
          button => _start = button,
          primary: true
        )
        .Offset(320, 230)
    );

  private View PreviewArea() =>
    E.ZStack(
      Surface(414, 312, new Color32(8, 10, 15, 255), 0.08f, 12),
      _preview.Frame(414, 312),
      Label(360, 100, 19, Muted, "", TextAlignmentOptions.Center, label => _previewHint = label),
      ActionButton(
        414,
        312,
        Local("Click to reveal", "클릭해서 보기"),
        Reveal,
        button => _reveal = button,
        reveal: true
      ),
      ActionButton(130, 36, Local("Reconnect", "다시 연결"), () => _onRetry?.Invoke(), button => _retry = button)
        .Offset(0, 106)
    );

  private static View Surface(float width, float height, Color fill, float borderAlpha, float radius) =>
    new Widget(width, height, rect => AddSurface(rect, fill, borderAlpha, radius));

  private static UIRoundedPanelGraphic AddSurface(RectTransform rect, Color fill, float borderAlpha, float radius)
  {
    var graphic = rect.gameObject.AddComponent<UIRoundedPanelGraphic>();
    graphic.Configure(fill, new Color(1, 1, 1, borderAlpha), 1, radius);
    return graphic;
  }

  private static View Label(
    float width,
    float height,
    float size,
    Color color,
    string value,
    TextAlignmentOptions alignment = TextAlignmentOptions.Left,
    Action<TMP_Text> mounted = null
  ) =>
    new Widget(
      width,
      height,
      rect =>
      {
        TMP_Text text = AddText(rect, size, color, value, alignment);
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

  private static View ActionButton(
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
    _cameraToggle.SetIsOnWithoutNotify(enabled);
    _liveToggle.SetIsOnWithoutNotify(liveVisible);
    _cameraToggle.interactable = _liveToggle.interactable = _reveal.interactable = supported;
    _start.interactable = !enabled || ready;
    _deviceName.text = device ?? Local("Default camera", "기본 카메라");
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
    _previewHint.text = enabled
      ? Local("Allow camera access\nto see your preview here.", "카메라 접근을 허용하면\n여기에서 영상을 볼 수 있어요.")
      : Local("Camera is off", "카메라가 꺼져 있어요");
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
