using TUFReplay.Replay.Timeline;
using UnityEngine;

namespace TUFReplay.Recording.Input;

internal static class MacOsInputPermissionNotice
{
  private const string SettingsUrl = "x-apple.systempreferences:com.apple.preference.security?Privacy_ListenEvent";

  public static void Show(string reason)
  {
    string title;
    string message;
    string actionLabel = null;
    System.Action action = null;

    if (IsMissingNativeComponent(reason))
    {
      title = "mac.missing";
      message = "mac.install";
    }
    else if (IsPermissionFailure(reason))
    {
      title = "mac.permission";
      message = "mac.allow";
      actionLabel = "settings.open";
      action = OpenSystemSettings;
    }
    else if (reason?.IndexOf("TapCreate", System.StringComparison.Ordinal) >= 0)
    {
      title = "mac.capture";
      message = "mac.check";
      actionLabel = "settings.open";
      action = OpenSystemSettings;
    }
    else
    {
      title = "mac.failed";
      message = "mac.restart";
    }

    string detail = string.IsNullOrWhiteSpace(reason) ? "unknown" : reason;

    if (
      !ReplayTimelineHud.ShowPersistentNotification(
        () =>
          (
            I18n.Get(title),
            I18n.Get(message) + I18n.Get("input.reason") + detail,
            actionLabel == null ? null : I18n.Get(actionLabel)
          ),
        action
      )
    )
      Main.Instance?.Log("[Recording/Input] Runtime notification UI is unavailable. reason=" + reason);
  }

  private static bool IsMissingNativeComponent(string reason) =>
    reason?.StartsWith("dylib_missing_or_invalid", System.StringComparison.Ordinal) == true;

  private static bool IsPermissionFailure(string reason) =>
    reason?.StartsWith("input_monitoring_", System.StringComparison.Ordinal) == true
    || reason?.IndexOf("Permission", System.StringComparison.Ordinal) >= 0;

  private static void OpenSystemSettings()
  {
    Application.OpenURL(SettingsUrl);
  }
}
