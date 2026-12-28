using TUFReplay.Shared.Credentials;
using static TestFixture;

internal static class LinuxCredentialStoreSuite
{
  internal static void RunAll(string root)
  {
    var keyring = new YouTubeLinkSuite.MemoryStore();
    var store = new LinuxCredentialStore(keyring);
    Assert(store.Load() == null, "A secret was read before one was saved.");
    store.Save("first-secret");
    store.Save("second-secret");
    Assert(
      !store.SessionOnly && new LinuxCredentialStore(keyring).Load() == "second-secret",
      "The keyring was bypassed."
    );
    store.Delete();
    Assert(keyring.Secret == null, "The keyring still holds the deleted token.");

    keyring.Refuses = true;
    store.Save("session-secret");
    Assert(store.SessionOnly && store.Load() == "session-secret", "The session cannot renew its access token.");
    keyring.Refuses = false;
    store.Save("rotated-secret");
    Assert(store.SessionOnly && store.Load() == "rotated-secret", "The session did not keep the new token in memory.");
    Assert(new LinuxCredentialStore(keyring).Load() == null, "A session token survived a restart.");
    store.Delete();
    Assert(store.Load() == null, "The session token survived unlinking.");

    // On the macOS test host neither Linux library is available. Exercise the real loader failure.
    if (OperatingSystem.IsMacOS())
    {
      var unavailable = new LinuxCredentialStore(new LinuxSecretService("YouTube:test"));
      unavailable.Save("unsaved");
      Assert(unavailable.SessionOnly && unavailable.Load() == "unsaved", "Missing libsecret prevented linking.");
    }

    string directory = Path.Combine(root, "data", "TUFReplay", "credentials");
    Directory.CreateDirectory(directory);
    string legacy = Path.Combine(directory, "81da8ab743a58876f741519ffec4e90d");
    File.WriteAllText(legacy, "old");
    File.WriteAllText(legacy + ".new", "interrupted");
    File.WriteAllText(Path.Combine(directory, "other"), "unrelated");
    LinuxCredentialStore.DeleteLegacyFiles("YouTube:client", directory);
    Assert(!File.Exists(legacy) && !File.Exists(legacy + ".new"), "An old plaintext token was left behind.");
    Assert(File.Exists(Path.Combine(directory, "other")), "Another account's file was deleted.");
    Console.WriteLine("PASS Linux credentials use the keyring or stay in memory and old plaintext files are removed");
  }
}
