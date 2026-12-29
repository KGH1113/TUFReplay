using System;
using TUFReplay.Replay.Sessions;
using TUFReplay.Replay.Transport;
using TUFReplay.Unity.Notifications;
using TUFReplay.Unity.ReplayTimeline;
using UnityEngine;
using UnityEngine.UI;

namespace TUFReplay.Replay.Timeline;

internal sealed class ReplayTimelineHud : MonoBehaviour
{
  private const int TimelineSortOrder = 32000;
  private static ReplayTimelineHud _instance;

  private ReplayTimelineView _view;
  private MicrophonePermissionWarningView _notificationView;
  private UIFloatingPanelDragHandle _panelDragHandle;
  private string _activeRunId;
  private long _lastElapsedSecond = -1L;
  private long _lastDurationSecond = -1L;
  private bool? _lastPlaying;
  private bool? _lastInteractable;
  private bool? _lastSeekInteractable;
  private bool _isScrubbing;
  private bool _replayPreparationNotificationVisible;

  // The HUD stays alive for the whole game. Hiding resets markers and refreshes the
  // dropdown's count labels, so run it once per transition instead of every idle frame.
  private bool _idleHidden;
  private long _scrubDurationTimeUs;
  private readonly Vector3[] _nativeControlCorners = new Vector3[4];
  private int _lastScreenWidth = -1;
  private int _lastScreenHeight = -1;

  internal static bool IsConsumingDragInput =>
    _instance != null
    && _instance._view != null
    && _instance._view.gameObject.activeInHierarchy
    && (
      _instance._panelDragHandle?.IsDragging == true || _instance._isScrubbing || _instance.IsPointerPressOverPanel()
    );

  internal static RectTransform OverlayRoot => _instance != null ? (RectTransform)_instance.transform : null;

  internal static void Initialize()
  {
    Shutdown();

    try
    {
      GameObject canvasObject = new GameObject(
        "TUFReplayTimelineCanvas",
        typeof(RectTransform),
        typeof(Canvas),
        typeof(CanvasScaler),
        typeof(GraphicRaycaster),
        typeof(ReplayTimelineHud)
      );
      DontDestroyOnLoad(canvasObject);

      Canvas canvas = canvasObject.GetComponent<Canvas>();
      canvas.renderMode = RenderMode.ScreenSpaceOverlay;
      canvas.overrideSorting = true;
      canvas.sortingOrder = TimelineSortOrder;

      CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
      scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
      scaler.referenceResolution = new Vector2(1920f, 1080f);
      scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
      scaler.matchWidthOrHeight = 0.5f;

      ReplayTimelineHud hud = canvasObject.GetComponent<ReplayTimelineHud>();
      _instance = hud;
      var root = (RectTransform)canvasObject.transform;
      hud._view = ReplayTimelineView.Create(root);
      hud._panelDragHandle = hud._view.GetComponentInChildren<UIFloatingPanelDragHandle>(true);
      hud._view.BindTogglePlayback(ReplaySessionService.TryTogglePauseFromTimeline);
      hud._view.BindSeekRelative(ReplaySessionService.TrySeekTimelineRelative);
      hud._view.BindScrub(hud.BeginScrub, hud.PreviewScrub, hud.CommitScrub, hud.CancelScrub);
      hud._view.BindExpandDocked(hud.ExpandDockedTimeline);
      hud._view.gameObject.SetActive(false);

      hud._notificationView = MicrophonePermissionWarningView.Create(root);
      hud._notificationView.ResetImmediate();
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("ReplayTimelineHud.Initialize", exception);
      Shutdown();
    }
  }

  internal static void Shutdown()
  {
    ReplayTimelineHud instance = _instance;
    _instance = null;
    if (instance == null)
      return;

    instance._notificationView?.ResetImmediate();
    if (instance.gameObject != null)
    {
      instance.gameObject.SetActive(false);
      Destroy(instance.gameObject);
    }
  }

  internal static bool ShowNotificationToast(string titleKey, string messageKey) =>
    ShowNotificationToast(titleKey, () => I18n.Get(messageKey));

  internal static bool ShowNotificationToast(string titleKey, Func<string> message)
  {
    MicrophonePermissionWarningView view = _instance?._notificationView;
    if (view == null)
      return false;

    return view.ShowToast(titleKey, message);
  }

  internal static bool ShowPersistentNotification(
    string title,
    string message,
    string actionLabel = null,
    Action action = null
  ) =>
    ShowPersistentNotification(
      () => (I18n.Get(title), I18n.Get(message), actionLabel == null ? null : I18n.Get(actionLabel)),
      action
    );

  internal static bool ShowPersistentNotification(
    Func<(string Title, string Message, string Label)> translate,
    Action action
  )
  {
    ReplayTimelineHud instance = _instance;
    MicrophonePermissionWarningView view = instance?._notificationView;
    if (view == null)
      return false;

    bool shown = view.ShowPersistent(translate, action);
    if (shown)
      instance._replayPreparationNotificationVisible = false;
    return shown;
  }

  internal static bool ShowReplayPreparationNotification(string title, string message)
  {
    ReplayTimelineHud instance = _instance;
    MicrophonePermissionWarningView view = instance?._notificationView;
    if (view == null)
      return false;

    bool shown = view.ShowPersistent(() => (I18n.Get(title), I18n.Get(message), null), null);
    instance._replayPreparationNotificationVisible = shown;
    return shown;
  }

  // The replay preparation notification with a progress line; called every frame while it runs.
  internal static bool ShowReplayPreparationProgress(string title, string message, float progress)
  {
    ReplayTimelineHud instance = _instance;
    MicrophonePermissionWarningView view = instance?._notificationView;
    if (view == null)
      return false;

    bool shown = view.ShowProgress(title, message, progress);
    instance._replayPreparationNotificationVisible = shown;
    return shown;
  }

  internal static void HideReplayPreparationNotification()
  {
    ReplayTimelineHud instance = _instance;
    if (instance?._replayPreparationNotificationVisible != true)
      return;

    instance._replayPreparationNotificationVisible = false;
    instance._notificationView?.ResetImmediate();
  }

  internal static void ResetNotification()
  {
    ReplayTimelineHud instance = _instance;
    if (instance == null)
      return;

    instance._replayPreparationNotificationVisible = false;
    instance._notificationView?.ResetImmediate();
  }

  private void Update()
  {
    if (_view == null)
      return;

    if (TimelineElements.Korean.Value != I18n.IsKorean)
      TimelineElements.Korean.Value = I18n.IsKorean;

    if (!ReplaySessionService.TryGetTimelineSnapshot(out ReplayTimelinePlaybackSnapshot snapshot))
    {
      if (ReplaySessionService.IsTimelineRestartPending)
      {
        SetTimelineControlsInteractable(false, false);
        return;
      }

      if (!_idleHidden)
        Hide();
      return;
    }

    _idleHidden = false;
    if (!string.Equals(_activeRunId, snapshot.RunId, StringComparison.Ordinal))
      BeginReplay(snapshot);

    if (!_view.gameObject.activeSelf)
      _view.gameObject.SetActive(true);

    if (_lastScreenWidth != Screen.width || _lastScreenHeight != Screen.height)
    {
      _lastScreenWidth = Screen.width;
      _lastScreenHeight = Screen.height;
      UpdatePlacementReference();
    }

    if (!_isScrubbing && !ReplaySessionService.IsTimelineRestartPending)
    {
      float progress =
        snapshot.DurationTimeUs > 0L ? (float)((double)snapshot.ElapsedTimeUs / snapshot.DurationTimeUs) : 0f;
      _view.SetProgress(progress);

      long elapsedSecond = snapshot.ElapsedTimeUs / 1_000_000L;
      long durationSecond = snapshot.DurationTimeUs / 1_000_000L;
      if (elapsedSecond != _lastElapsedSecond || durationSecond != _lastDurationSecond)
      {
        _lastElapsedSecond = elapsedSecond;
        _lastDurationSecond = durationSecond;
        _view.SetTime(elapsedSecond, durationSecond);
      }
    }

    bool playing = !snapshot.Paused;
    if (_lastPlaying != playing)
    {
      _lastPlaying = playing;
      _view.SetPlaying(playing);
    }
    SetTimelineControlsInteractable(snapshot.CanTogglePause, snapshot.CanSeek);
  }

  private void SetTimelineControlsInteractable(bool canTogglePause, bool canSeek)
  {
    if (_lastInteractable != canTogglePause)
    {
      _lastInteractable = canTogglePause;
      _view.SetPlaybackControlInteractable(canTogglePause);
    }
    if (_lastSeekInteractable != canSeek)
    {
      _lastSeekInteractable = canSeek;
      _view.SetSeekControlsInteractable(canSeek);
    }
  }

  private void BeginReplay(ReplayTimelinePlaybackSnapshot snapshot)
  {
    _activeRunId = snapshot.RunId;
    _lastElapsedSecond = -1L;
    _lastDurationSecond = -1L;
    _lastPlaying = null;
    _lastInteractable = null;
    _lastSeekInteractable = null;
    _isScrubbing = false;
    _scrubDurationTimeUs = 0L;
    _lastScreenWidth = Screen.width;
    _lastScreenHeight = Screen.height;
    _view.ResetJudgmentFilter();
    _view.SetJudgmentMarkers(Array.Empty<ReplayJudgmentMarker>());
    _view.SetRunEnd(
      snapshot.RunEndTimeUs < snapshot.DurationTimeUs
        ? ReplaySessionService.ToNormalizedTimelineTime(snapshot.RunEndTimeUs, snapshot.DurationTimeUs)
        : 1f
    );
    if (ReplaySessionService.TryGetTimelineJudgments(out ReplayTimelineJudgmentSnapshot[] judgments))
    {
      ReplayJudgmentMarker[] markers = new ReplayJudgmentMarker[judgments.Length];
      for (int i = 0; i < judgments.Length; i++)
      {
        markers[i] = new ReplayJudgmentMarker(
          ReplaySessionService.ToNormalizedTimelineTime(judgments[i].TimeUs, snapshot.DurationTimeUs),
          ToViewJudgmentKind(judgments[i].Kind)
        );
      }
      _view.SetJudgmentMarkers(markers);
    }
    ResetPlacement();
  }

  private static ReplayJudgmentKind ToViewJudgmentKind(ReplayTimelineJudgmentKind kind)
  {
    switch (kind)
    {
      case ReplayTimelineJudgmentKind.Overload:
        return ReplayJudgmentKind.Overload;
      case ReplayTimelineJudgmentKind.TooEarly:
        return ReplayJudgmentKind.TooEarly;
      case ReplayTimelineJudgmentKind.Early:
        return ReplayJudgmentKind.Early;
      case ReplayTimelineJudgmentKind.EarlyPerfect:
        return ReplayJudgmentKind.EarlyPerfect;
      case ReplayTimelineJudgmentKind.Perfect:
      case ReplayTimelineJudgmentKind.PerfectMinus:
      case ReplayTimelineJudgmentKind.XPerfect:
      case ReplayTimelineJudgmentKind.PerfectPlus:
        return ReplayJudgmentKind.Perfect;
      case ReplayTimelineJudgmentKind.LatePerfect:
        return ReplayJudgmentKind.LatePerfect;
      case ReplayTimelineJudgmentKind.Late:
        return ReplayJudgmentKind.Late;
      case ReplayTimelineJudgmentKind.TooLate:
        return ReplayJudgmentKind.TooLate;
      case ReplayTimelineJudgmentKind.Miss:
        return ReplayJudgmentKind.Miss;
      default:
        throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
    }
  }

  private void Hide()
  {
    CancelScrub();
    _view.CloseJudgmentDropdown();
    _view.SetJudgmentMarkers(Array.Empty<ReplayJudgmentMarker>());
    if (_view.gameObject.activeSelf)
      _view.gameObject.SetActive(false);
    _activeRunId = null;
    _idleHidden = true;
  }

  private void BeginScrub()
  {
    if (_isScrubbing)
      return;
    if (!ReplaySessionService.TryGetTimelineSnapshot(out ReplayTimelinePlaybackSnapshot snapshot))
      return;
    if (!snapshot.CanSeek || !ReplaySessionService.BeginTimelineScrub())
      return;

    _isScrubbing = true;
    _scrubDurationTimeUs = snapshot.DurationTimeUs;
  }

  private void PreviewScrub(float normalized)
  {
    if (!_isScrubbing)
      return;

    normalized = Mathf.Clamp01(normalized);
    double durationSeconds = _scrubDurationTimeUs / 1_000_000d;
    _view.SetProgress(normalized);
    _view.SetTime(durationSeconds * normalized, durationSeconds);
    ReplaySessionService.PreviewTimelineScrub(normalized);
  }

  private void CommitScrub(float normalized)
  {
    if (!_isScrubbing)
      return;

    _isScrubbing = false;
    ReplaySessionService.CommitTimelineScrub(normalized);
    ResetTimeCache();
  }

  private void CancelScrub()
  {
    if (!_isScrubbing)
      return;

    _isScrubbing = false;
    ReplaySessionService.CancelTimelineScrub();
    ResetTimeCache();
  }

  private void ResetTimeCache()
  {
    _scrubDurationTimeUs = 0L;
    _lastElapsedSecond = -1L;
    _lastDurationSecond = -1L;
  }

  private bool IsPointerPressOverPanel()
  {
    return (Input.GetMouseButton(0) || Input.GetMouseButton(2))
      && _panelDragHandle?.ContainsScreenPoint(Input.mousePosition) == true;
  }

  private void ResetPlacement()
  {
    bool hasNativeControls = TryGetNativeControlsScreenRect(out Rect nativeControls);
    _view.ResetPlacementDocked(nativeControls, hasNativeControls);
  }

  private void UpdatePlacementReference()
  {
    bool hasNativeControls = TryGetNativeControlsScreenRect(out Rect nativeControls);
    _view.UpdatePlacementReference(nativeControls, hasNativeControls);
  }

  private void ExpandDockedTimeline()
  {
    UpdatePlacementReference();
    _view.ExpandDockedToDefault();
  }

  private bool TryGetNativeControlsScreenRect(out Rect screenRect)
  {
    screenRect = default;
    scnEditor editor = scnEditor.instance;
    if (editor == null)
      return false;

    bool hasBounds = false;
    IncludeNativeControl(editor.editorDifficultySelector?.transform as RectTransform, ref screenRect, ref hasBounds);
    IncludeNativeControl(editor.buttonNoFail?.transform as RectTransform, ref screenRect, ref hasBounds);
    IncludeNativeControl(editor.buttonAuto?.transform as RectTransform, ref screenRect, ref hasBounds);
    return hasBounds;
  }

  private void IncludeNativeControl(RectTransform rect, ref Rect screenRect, ref bool hasBounds)
  {
    if (rect == null || !rect.gameObject.activeInHierarchy)
      return;

    Canvas canvas = rect.GetComponentInParent<Canvas>();
    Camera eventCamera =
      canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
    rect.GetWorldCorners(_nativeControlCorners);
    for (int cornerIndex = 0; cornerIndex < _nativeControlCorners.Length; cornerIndex++)
    {
      Vector2 point = RectTransformUtility.WorldToScreenPoint(eventCamera, _nativeControlCorners[cornerIndex]);
      if (!hasBounds)
      {
        screenRect = new Rect(point, Vector2.zero);
        hasBounds = true;
        continue;
      }

      screenRect.xMin = Mathf.Min(screenRect.xMin, point.x);
      screenRect.xMax = Mathf.Max(screenRect.xMax, point.x);
      screenRect.yMin = Mathf.Min(screenRect.yMin, point.y);
      screenRect.yMax = Mathf.Max(screenRect.yMax, point.y);
    }
  }

  private void OnDestroy()
  {
    CancelScrub();
    _notificationView?.ResetImmediate();
    if (_instance == this)
      _instance = null;
  }
}
