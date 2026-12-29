using System.Collections.Generic;
using TUFReplay.Replay.Timeline;
using UnityEngine;

namespace TUFReplay.Recording.Input;

// Linux has no settings page to open, so the notice copies the terminal commands that grant
// the access instead.
internal static class LinuxInputPermissionNotice
{
  internal const string UinputRule =
    "KERNEL==\"uinput\", SUBSYSTEM==\"misc\", GROUP=\"input\", MODE=\"0660\", OPTIONS+=\"static_node=uinput\"";
  internal const string UinputRulePath = "/etc/udev/rules.d/99-tufreplay-uinput.rules";

  public static void Show(bool missingInputGroup, string replayFailure)
  {
    LinuxInputPermissionCopy copy = Create(missingInputGroup, replayFailure, I18n.IsKorean);
    if (copy.Commands != null)
      Main.Instance?.Log("[Recording/Input] Commands that grant Linux input access:\n" + copy.Commands);
    bool shown = ReplayTimelineHud.ShowPersistentNotification(
      () =>
      {
        var localized = Create(missingInputGroup, replayFailure, I18n.IsKorean);
        return (localized.Title, localized.Message, localized.ActionLabel);
      },
      copy.Commands == null ? null : () => GUIUtility.systemCopyBuffer = copy.Commands
    );
    if (!shown)
      Main.Instance?.Log("[Recording/Input] Runtime notification UI is unavailable.");
  }

  internal static LinuxInputPermissionCopy Create(bool missingInputGroup, string replayFailure, bool korean)
  {
    bool uinputMissing = replayFailure == "uinput_missing";
    bool needsUinput = uinputMissing || replayFailure == "uinput_permission_denied";
    bool otherReplayFailure = replayFailure != null && !needsUinput;

    var commands = new List<string>();
    if (missingInputGroup)
      commands.Add("sudo usermod -aG input \"$USER\"");
    if (uinputMissing)
    {
      commands.Add("echo uinput | sudo tee /etc/modules-load.d/uinput.conf");
      commands.Add("sudo modprobe uinput");
    }
    if (needsUinput)
    {
      commands.Add("echo '" + UinputRule + "' | sudo tee " + UinputRulePath);
      commands.Add("sudo udevadm control --reload-rules && sudo udevadm trigger --name-match=uinput");
    }

    string title;
    string message;
    if (missingInputGroup && needsUinput)
    {
      title = I18n.Get("linux.both", korean);
      message = I18n.Get("linux.bothHelp", korean);
    }
    else if (missingInputGroup)
    {
      title = I18n.Get("linux.record", korean);
      message = I18n.Get("linux.recordHelp", korean);
    }
    else if (needsUinput)
    {
      title = I18n.Get("linux.replay", korean);
      message = I18n.Get("linux.replayHelp", korean);
    }
    else
    {
      title = I18n.Get("linux.replay", korean);
      message = I18n.Get("linux.failed", korean);
    }

    var reasons = new List<string>();
    if (missingInputGroup)
      reasons.Add("input_group_missing");
    if (replayFailure != null)
      reasons.Add(replayFailure);
    message += I18n.Get("input.reason", korean) + string.Join(", ", reasons);
    if (otherReplayFailure && missingInputGroup)
      message += I18n.Get("linux.alsoFailed", korean);

    return new LinuxInputPermissionCopy(
      title,
      message,
      commands.Count == 0 ? null : I18n.Get("linux.copy", korean),
      commands.Count == 0 ? null : string.Join("\n", commands)
    );
  }
}

internal readonly struct LinuxInputPermissionCopy
{
  public readonly string Title;
  public readonly string Message;
  public readonly string ActionLabel;
  public readonly string Commands;

  public LinuxInputPermissionCopy(string title, string message, string actionLabel, string commands)
  {
    Title = title;
    Message = message;
    ActionLabel = actionLabel;
    Commands = commands;
  }
}
