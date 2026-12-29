using System;
using ElementUI;
using ElementUI.Ugui;
using TMPro;
using TUFReplay.UI;
using UnityEngine;
using UnityEngine.EventSystems;

namespace TUFReplay.Unity.Notifications
{
  [DisallowMultipleComponent]
  internal sealed class MicrophonePermissionWarningView : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
  {
    private const float DefaultToastDuration = 5f;
    private const float ShowDuration = 0.16f;
    private const float HideDuration = 0.12f;
    private const float HiddenOffset = -6f;
    private const float MinWidth = 300f;
    private const float MaxWidth = 520f;
    private const float MinHeight = 72f;
    private const float MaxHeight = 360f;
    private const float ScreenMargin = 18f;
    private const float HorizontalPadding = 16f;
    private const float TopPadding = 14f;
    private const float HeaderMinHeight = 26f;
    private const float HeaderGap = 8f;
    private const float TitleLeadingInset = 52f;
    private const float TitleTrailingInset = 44f;
    private const float ToastBottomReserve = 18f;
    private const float PersistentBottomPadding = 16f;
    private const float PersistentActionReserve = 58f;
    private const float ActionHorizontalPadding = 20f;
    private const float MinActionWidth = 112f;

    private CanvasGroup canvasGroup;
    private readonly NotificationContents contents = new();
    private RectTransform rectTransform;
    private Vector2 restingPosition;
    private NotificationState state;
    private float stateElapsed;
    private float remaining;
    private float toastDuration;
    private bool hovered;
    private bool progressMode;
    private int reflowedMessageLength;
    private Action action;

    public static MicrophonePermissionWarningView Create(RectTransform parent)
    {
      GameObject root = new("RuntimeNotificationRuntime", typeof(RectTransform), typeof(CanvasGroup));
      RectTransform rect = (RectTransform)root.transform;
      rect.SetParent(parent, false);
      rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 0f);
      rect.anchoredPosition = new Vector2(-18f, 88f);
      rect.sizeDelta = new Vector2(420f, 108f);
      var view = root.AddComponent<MicrophonePermissionWarningView>();
      view.rectTransform = rect;
      view.restingPosition = rect.anchoredPosition;
      view.canvasGroup = root.GetComponent<CanvasGroup>();
      view.contents.Dismiss = view.Dismiss;
      view.contents.InvokeAction = () => view.action?.Invoke();
      UiHost.Mount(rect, ReplayUiFont.Backend, view.contents);
      view.ResetImmediate();
      return view;
    }

    private Func<(string Title, string Message, string Label)> translate;
    private bool korean;

    public bool ShowToast(string titleKey, Func<string> message, float duration = DefaultToastDuration)
    {
      if (state is NotificationState.ShowingPersistent or NotificationState.PersistentVisible)
        return false;

      toastDuration = Mathf.Max(0.1f, duration);
      remaining = toastDuration;
      progressMode = false;
      translate = () => (I18n.Get(titleKey), message(), null);
      var copy = translate();
      return Present(copy.Title, copy.Message, false, null, null);
    }

    public bool ShowPersistent(Func<(string Title, string Message, string Label)> localize, Action actionCallback)
    {
      remaining = 0f;
      progressMode = false;
      translate = localize;
      var copy = translate();
      return Present(copy.Title, copy.Message, true, copy.Label, actionCallback);
    }

    // A persistent notification whose bottom line shows how far a task is. Showing it again while it
    // is up only changes the text and the line, so it can be called every frame.
    public bool ShowProgress(string title, string message, float progress)
    {
      float fill = Mathf.Clamp01(progress);
      if (progressMode && state is NotificationState.ShowingPersistent or NotificationState.PersistentVisible)
      {
        string text = string.IsNullOrWhiteSpace(message) ? string.Empty : message.Trim();
        string heading = string.IsNullOrWhiteSpace(title) ? "TUFReplay" : title.Trim();
        bool textChanged = !string.Equals(contents.Message.text, text, StringComparison.Ordinal);
        bool titleChanged = !string.Equals(contents.Title.text, heading, StringComparison.Ordinal);
        if (textChanged)
          contents.Message.text = text;
        if (titleChanged)
          contents.Title.text = heading;
        // Counters change every frame; the size only follows when the text grows or the step changes.
        if (titleChanged || text.Length > reflowedMessageLength)
        {
          Reflow(true, false);
          Runtime.Flush();
        }
        contents.ProgressFill.fillAmount = fill;
        return true;
      }

      remaining = 0f;
      translate = null;
      progressMode = true;
      bool shown = Present(title, message, true, null, null);
      contents.ProgressFill.fillAmount = fill;
      return shown;
    }

    public void Dismiss()
    {
      if (state is NotificationState.Hidden or NotificationState.Hiding)
        return;

      enabled = true;
      hovered = false;
      state = NotificationState.Hiding;
      stateElapsed = 0f;
      canvasGroup.interactable = false;
      canvasGroup.blocksRaycasts = false;
    }

    public void ResetImmediate()
    {
      state = NotificationState.Hidden;
      stateElapsed = 0f;
      remaining = 0f;
      hovered = false;
      progressMode = false;
      action = null;
      translate = null;
      enabled = false;
      if (canvasGroup != null)
      {
        canvasGroup.alpha = 0f;
        canvasGroup.interactable = false;
        canvasGroup.blocksRaycasts = false;
      }
      if (contents.ProgressFill != null)
        contents.ProgressFill.fillAmount = 0f;
      if (rectTransform != null)
        rectTransform.anchoredPosition = restingPosition;
      if (gameObject.activeSelf)
        gameObject.SetActive(false);
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
      hovered = state == NotificationState.ToastVisible;
    }

    public void OnPointerExit(PointerEventData eventData)
    {
      hovered = false;
    }

    private void Update()
    {
      if (state == NotificationState.Hidden)
        return;

      if (translate != null && korean != I18n.IsKorean)
      {
        korean = I18n.IsKorean;
        var copy = translate();
        contents.Title.text = copy.Title;
        contents.Message.text = copy.Message;
        contents.ActionLabel.text = copy.Label ?? string.Empty;
        Reflow(!contents.ShowProgress.Value, contents.ShowAction.Value);
        Runtime.Flush();
      }

      float deltaTime = Time.unscaledDeltaTime;
      stateElapsed += deltaTime;
      switch (state)
      {
        case NotificationState.ShowingToast:
        case NotificationState.ShowingPersistent:
        {
          float progress = Mathf.Clamp01(stateElapsed / ShowDuration);
          float eased = 1f - Mathf.Pow(1f - progress, 3f);
          canvasGroup.alpha = eased;
          rectTransform.anchoredPosition = restingPosition + new Vector2(0f, Mathf.Lerp(HiddenOffset, 0f, eased));
          if (progress >= 1f)
          {
            state =
              state == NotificationState.ShowingToast
                ? NotificationState.ToastVisible
                : NotificationState.PersistentVisible;
            stateElapsed = 0f;
            rectTransform.anchoredPosition = restingPosition;
            if (state == NotificationState.PersistentVisible)
              enabled = false;
          }
          break;
        }
        case NotificationState.ToastVisible:
          if (!hovered)
          {
            remaining = Mathf.Max(0f, remaining - deltaTime);
            contents.ProgressFill.fillAmount = remaining / toastDuration;
            if (remaining <= 0f)
              Dismiss();
          }
          break;
        case NotificationState.Hiding:
        {
          float progress = Mathf.Clamp01(stateElapsed / HideDuration);
          canvasGroup.alpha = 1f - progress;
          if (progress >= 1f)
            ResetImmediate();
          break;
        }
      }
    }

    private bool Present(string title, string message, bool persistent, string actionText, Action actionCallback)
    {
      korean = I18n.IsKorean;
      contents.Title.text = string.IsNullOrWhiteSpace(title) ? "TUFReplay" : title.Trim();
      contents.Message.text = string.IsNullOrWhiteSpace(message) ? string.Empty : message.Trim();
      action = actionCallback;
      bool hasAction = persistent && action != null && !string.IsNullOrWhiteSpace(actionText);
      contents.ActionLabel.text = hasAction ? actionText.Trim() : string.Empty;
      contents.ShowAction.Value = hasAction;
      contents.ShowProgress.Value = !persistent || progressMode;
      contents.SetTone(progressMode);
      Reflow(persistent, hasAction);
      reflowedMessageLength = contents.Message.text.Length;
      stateElapsed = 0f;
      hovered = false;
      state = persistent ? NotificationState.ShowingPersistent : NotificationState.ShowingToast;
      contents.ProgressFill.fillAmount = persistent ? 0f : 1f;
      canvasGroup.alpha = 0f;
      canvasGroup.interactable = true;
      canvasGroup.blocksRaycasts = true;
      rectTransform.anchoredPosition = restingPosition + new Vector2(0f, HiddenOffset);
      enabled = true;
      if (!gameObject.activeSelf)
        gameObject.SetActive(true);
      Runtime.Flush();
      return true;
    }

    private void Reflow(bool persistent, bool hasAction)
    {
      RectTransform parentRect = rectTransform.parent as RectTransform;
      float availableCanvasWidth =
        parentRect != null && parentRect.rect.width > 0f ? parentRect.rect.width - ScreenMargin * 2f : MaxWidth;
      float maximumWidth = Mathf.Max(1f, Mathf.Min(MaxWidth, availableCanvasWidth));
      float minimumWidth = Mathf.Min(MinWidth, maximumWidth);

      Vector2 titlePreferred = contents.Title.GetPreferredValues(contents.Title.text, Mathf.Infinity, Mathf.Infinity);
      Vector2 messageUnwrapped = contents.Message.GetPreferredValues(
        contents.Message.text,
        Mathf.Infinity,
        Mathf.Infinity
      );
      float desiredWidth = Mathf.Max(
        MinWidth,
        TitleLeadingInset + titlePreferred.x + TitleTrailingInset,
        HorizontalPadding * 2f + messageUnwrapped.x
      );

      Vector2 actionPreferred = Vector2.zero;
      if (hasAction)
      {
        actionPreferred = contents.ActionLabel.GetPreferredValues(
          contents.ActionLabel.text,
          Mathf.Infinity,
          Mathf.Infinity
        );
        desiredWidth = Mathf.Max(desiredWidth, HorizontalPadding * 2f + actionPreferred.x + ActionHorizontalPadding);
      }

      float width = Mathf.Clamp(desiredWidth, minimumWidth, maximumWidth);
      float titleWidth = Mathf.Max(1f, width - TitleLeadingInset - TitleTrailingInset);
      contents.Title.overflowMode =
        titlePreferred.x > titleWidth ? TextOverflowModes.Ellipsis : TextOverflowModes.Overflow;

      float messageWidth = Mathf.Max(1f, width - HorizontalPadding * 2f);
      Vector2 messagePreferred = contents.Message.GetPreferredValues(
        contents.Message.text,
        messageWidth,
        Mathf.Infinity
      );
      float messageTop = TopPadding + HeaderMinHeight + HeaderGap;
      float bottomReserve =
        persistent && !progressMode
          ? hasAction
            ? PersistentActionReserve
            : PersistentBottomPadding
          : ToastBottomReserve;
      float desiredHeight = messageTop + messagePreferred.y + bottomReserve;

      float availableCanvasHeight =
        parentRect != null && parentRect.rect.height > 0f
          ? parentRect.rect.height - Mathf.Max(0f, restingPosition.y) - ScreenMargin
          : MaxHeight;
      float maximumHeight = Mathf.Max(MinHeight, Mathf.Min(MaxHeight, availableCanvasHeight));
      float height = Mathf.Clamp(desiredHeight, MinHeight, maximumHeight);
      float messageHeight = Mathf.Max(0f, height - messageTop - bottomReserve);

      contents.MessageInsets.Value = new Insets(messageTop, HorizontalPadding, bottomReserve, HorizontalPadding);
      contents.Message.overflowMode =
        messagePreferred.y > messageHeight + 0.01f ? TextOverflowModes.Ellipsis : TextOverflowModes.Overflow;

      if (hasAction)
      {
        float maximumActionWidth = Mathf.Max(1f, width - HorizontalPadding * 2f);
        contents.ActionWidth.Value = Mathf.Clamp(
          actionPreferred.x + ActionHorizontalPadding,
          Mathf.Min(MinActionWidth, maximumActionWidth),
          maximumActionWidth
        );
      }

      rectTransform.sizeDelta = new Vector2(width, height);
      reflowedMessageLength = contents.Message.text.Length;
    }

    private enum NotificationState
    {
      Hidden,
      ShowingToast,
      ToastVisible,
      ShowingPersistent,
      PersistentVisible,
      Hiding,
    }
  }
}
