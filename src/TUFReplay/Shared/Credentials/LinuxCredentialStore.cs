using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace TUFReplay.Shared.Credentials;

// Steam's container and some desktops have no accessible Secret Service. In that case the
// player can still upload until the game closes, without ever putting a token in a file.
internal sealed class LinuxCredentialStore : ICredentialStore
{
  private readonly ICredentialStore _keyring;
  private string _sessionSecret;

  internal bool SessionOnly { get; private set; }

  public LinuxCredentialStore(string account)
    : this(new LinuxSecretService(account))
  {
    _ = Task.Run(() => DeleteLegacyFiles(account, DefaultDirectory()));
  }

  internal LinuxCredentialStore(ICredentialStore keyring) => _keyring = keyring;

  public string Load() => SessionOnly ? _sessionSecret : _keyring.Load();

  public void Save(string secret)
  {
    // A rotated token must stay in memory too, even if the keyring has since been unlocked.
    if (!SessionOnly)
      try
      {
        _keyring.Save(secret);
        return;
      }
      catch (CredentialStoreException)
      {
        SessionOnly = true;
      }
    _sessionSecret = secret;
  }

  public void Delete()
  {
    if (!SessionOnly)
      _keyring.Delete();
    _sessionSecret = null;
  }

  // Retire only this account's old plaintext file and any interrupted write. Never read either.
  internal static void DeleteLegacyFiles(string account, string directory)
  {
    using SHA256 hash = SHA256.Create();
    byte[] digest = hash.ComputeHash(Encoding.UTF8.GetBytes(account));
    string path = Path.Combine(directory, BitConverter.ToString(digest, 0, 16).Replace("-", "").ToLowerInvariant());
    foreach (string file in new[] { path, path + ".new" })
      try
      {
        File.Delete(file);
      }
      catch (DirectoryNotFoundException) { }
      catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
      {
        Main.Instance?.Log("[Credentials] Could not remove a legacy credential file.");
      }
  }

  private static string DefaultDirectory()
  {
    string data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
    if (string.IsNullOrEmpty(data) || !Path.IsPathRooted(data))
      data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
    return Path.Combine(data, "TUFReplay", "credentials");
  }
}
