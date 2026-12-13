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
    LinuxInputPermissionCopy copy = Create(
      missingInputGroup,
      replayFailure,
      RDString.language == SystemLanguage.Korean
    );
    if (copy.Commands != null)
      Main.Instance?.Log("[Recording/Input] Commands that grant Linux input access:\n" + copy.Commands);
    bool shown = ReplayTimelineHud.ShowPersistentNotification(
      copy.Title,
      copy.Message,
      copy.ActionLabel,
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
      title = korean ? "키 입력을 녹화하거나 재생할 수 없어요" : "Keys can't be recorded or replayed";
      message = korean
        ? "Linux에서는 input 그룹만 키보드를 읽고 가상 키보드를 만들 수 있어요. 명령어를 복사해 터미널에서 실행한 뒤, 로그아웃했다가 다시 로그인하고 게임을 다시 시작해 주세요."
        : "On Linux, only the input group can read keyboards and create virtual ones. Copy the commands and run them in a terminal, then sign out, sign back in, and restart the game.";
    }
    else if (missingInputGroup)
    {
      title = korean ? "키 입력을 녹화할 수 없어요" : "Keys can't be recorded";
      message = korean
        ? "Linux에서는 input 그룹만 키보드를 읽을 수 있어서, 지금은 키 입력 없이 플레이만 저장돼요. 명령어를 복사해 터미널에서 실행한 뒤, 로그아웃했다가 다시 로그인하고 게임을 다시 시작해 주세요."
        : "On Linux, only the input group can read keyboards, so runs are saved without their keys. Copy the command and run it in a terminal, then sign out, sign back in, and restart the game.";
    }
    else if (needsUinput)
    {
      title = korean ? "리플레이에서 키를 누를 수 없어요" : "Replays can't press keys";
      message = korean
        ? "리플레이는 /dev/uinput으로 키를 누르는데, 지금 계정은 이 장치를 열 수 없어요. 명령어를 복사해 터미널에서 실행한 뒤 게임을 다시 시작해 주세요."
        : "Replays press keys through /dev/uinput, which this account can't open. Copy the commands and run them in a terminal, then restart the game.";
    }
    else
    {
      title = korean ? "리플레이에서 키를 누를 수 없어요" : "Replays can't press keys";
      message = korean
        ? "TUFReplay가 가상 키보드를 만들지 못했어요. 게임을 다시 시작해 주세요. 계속되면 게임 로그를 확인해 주세요."
        : "TUFReplay couldn't create its virtual keyboard. Restart the game, and check the game log if it happens again.";
    }

    var reasons = new List<string>();
    if (missingInputGroup)
      reasons.Add("input_group_missing");
    if (replayFailure != null)
      reasons.Add(replayFailure);
    message += (korean ? "\n원인: " : "\nReason: ") + string.Join(", ", reasons);
    if (otherReplayFailure && missingInputGroup)
      message += korean
        ? "\n리플레이용 가상 키보드도 만들지 못했어요. 게임을 다시 시작해도 계속되면 게임 로그를 확인해 주세요."
        : "\nThe replay keyboard couldn't be created either. Check the game log if it happens again after a restart.";

    return new LinuxInputPermissionCopy(
      title,
      message,
      commands.Count == 0 ? null : (korean ? "명령어 복사" : "Copy commands"),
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
