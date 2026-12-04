using System.IO;
using TUFReplay.Shared.Native;
using TUFReplay.Shared.NativeInput;
using TUFReplay.Shared.Unity;

namespace TUFReplay.Recording.Input;

// Checked when the game starts, as macOS Input Monitoring is: recording reads /dev/input, which
// takes the input group, and replays press keys through the uinput device. Without either,
// runs would quietly save without keys or replays would press nothing.
internal static class LinuxInputAccess
{
  private const string InputDirectory = "/dev/input";
  private static bool _initialized;

  // After LinuxReplayInputDevice.InitializeAtGameStart, whose result it reports.
  public static void InitializeAtGameStart()
  {
    if (_initialized || !LinuxLibc.IsSupportedProcess)
      return;
    _initialized = true;
    bool canRecord = CanReadInputDevices();
    bool canReplay = LinuxReplayInputDevice.TryGet(out _, out string replayFailure);
    if (canRecord && canReplay)
      return;
    bool missingInputGroup = !canRecord;
    string failure = canReplay ? null : replayFailure;
    Main.Instance?.Log(
      "[Recording/Input] Linux input access is missing. record=" + canRecord + ", replay=" + (failure ?? "ok")
    );
    UnityMainThread.Post(() => LinuxInputPermissionNotice.Show(missingInputGroup, failure));
  }

  // SkyHook needs every node readable too; with one it cannot read, it falls back to X11.
  internal static bool CanReadInputDevices()
  {
    string[] nodes;
    try
    {
      nodes = Directory.GetFiles(InputDirectory, "event*");
    }
    catch (IOException)
    {
      return true;
    }
    catch (System.UnauthorizedAccessException)
    {
      return false;
    }
    foreach (string node in nodes)
    {
      if (LinuxLibc.Access(node, LinuxLibc.ReadAccess) != 0)
        return false;
    }
    return true;
  }
}
