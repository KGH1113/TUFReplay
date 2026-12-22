using System.Diagnostics;
using TUFReplay.Shared.Credentials;
using static TestFixture;

// The credential file on Linux: readable by its owner only, from the moment it exists.
internal static class LinuxCredentialStoreSuite
{
  internal static void RunAll(string root)
  {
    string directory = Path.Combine(root, "data", "TUFReplay", "credentials");
    var store = new LinuxFileCredentialStore("YouTube:client", directory);
    Assert(store.Load() == null, "A secret was read before one was saved.");
    store.Delete();

    store.Save("first-secret");
    Assert(store.Load() == "first-secret", "The secret did not read back.");
    Assert(Mode(directory) == "700", "Others can look into the credential folder: " + Mode(directory));
    Assert(Mode(store.FilePath) == "600", "Others can read the credential file: " + Mode(store.FilePath));
    Assert(!Path.GetFileName(store.FilePath).Contains("client"), "The file name tells whose secret it is.");

    store.Save("second-secret");
    Assert(store.Load() == "second-secret" && Mode(store.FilePath) == "600", "The secret was not replaced safely.");
    Assert(Directory.GetFiles(directory).Length == 1, "Replacing the secret left another file behind.");
    Assert(
      new LinuxFileCredentialStore("YouTube:other", directory).Load() == null,
      "Another account's secret was returned."
    );

    store.Delete();
    Assert(store.Load() == null && !File.Exists(store.FilePath), "The secret was not deleted.");
    Console.WriteLine("PASS the Linux credential file is readable by its owner only");
  }

  private static string Mode(string path)
  {
    using var stat = Process.Start(
      new ProcessStartInfo("stat", "-c %a \"" + path + "\"") { RedirectStandardOutput = true }
    );
    string mode = stat.StandardOutput.ReadToEnd().Trim();
    stat.WaitForExit();
    return mode;
  }
}
