using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using TUFReplay.Shared.Native;

namespace TUFReplay.Shared.Credentials;

// Linux has no store every player has: a Secret Service needs a desktop keyring that Steam Deck's
// game mode, minimal window managers and Steam's container may not offer. The secret is a file only
// this user can read, as other command-line tools do, and outside the Mods folder, which people zip
// and share. Another program running as this user can read it, as it could read an unlocked keyring.
internal sealed class LinuxFileCredentialStore : ICredentialStore
{
  private const int OwnerReadWrite = 0x180; // 0600
  private const int OwnerOnlyDirectory = 0x1C0; // 0700

  private readonly string _directory;
  private readonly string _path;

  public LinuxFileCredentialStore(string account)
    : this(account, DefaultDirectory()) { }

  internal LinuxFileCredentialStore(string account, string directory)
  {
    _directory = directory;
    using SHA256 hash = SHA256.Create();
    byte[] digest = hash.ComputeHash(Encoding.UTF8.GetBytes(account));
    _path = Path.Combine(directory, BitConverter.ToString(digest, 0, 16).Replace("-", "").ToLowerInvariant());
  }

  internal string FilePath => _path;

  public string Load()
  {
    try
    {
      var file = new FileInfo(_path);
      if (!file.Exists)
        return null;
      if (file.Length > CredentialStore.MaximumBytes)
        throw new CredentialStoreException("The credential file is not one TUFReplay saved.");
      string secret = File.ReadAllText(_path, Encoding.UTF8);
      return secret.Length == 0 ? null : secret;
    }
    catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
    {
      throw Failure("read", exception.Message);
    }
  }

  // Written beside the old file and moved over it, so a crash never leaves half a secret.
  public void Save(string secret)
  {
    string temporary = _path + ".new";
    try
    {
      Directory.CreateDirectory(Path.GetDirectoryName(_directory));
      if (!Directory.Exists(_directory) && LinuxLibc.MakeDirectory(_directory, OwnerOnlyDirectory) != 0)
        throw Failure("saved", "errno=" + Marshal.GetLastWin32Error());
      File.Delete(temporary);
      WriteOwnerOnly(temporary, Encoding.UTF8.GetBytes(secret));
      File.Delete(_path);
      File.Move(temporary, _path);
    }
    catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
    {
      throw Failure("saved", exception.Message);
    }
  }

  public void Delete()
  {
    try
    {
      File.Delete(_path);
    }
    catch (DirectoryNotFoundException) { }
    catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
    {
      throw Failure("deleted", exception.Message);
    }
  }

  // The mode is set as the file is created, so it is never readable by others, even for a moment.
  private static unsafe void WriteOwnerOnly(string path, byte[] bytes)
  {
    int file = LinuxLibc.Create(
      path,
      LinuxLibc.OpenWriteOnly | LinuxLibc.OpenCreate | LinuxLibc.OpenExclusive | LinuxLibc.OpenCloseOnExec,
      OwnerReadWrite
    );
    if (file < 0)
      throw Failure("saved", "errno=" + Marshal.GetLastWin32Error());
    try
    {
      fixed (byte* start = bytes)
      {
        int written = 0;
        while (written < bytes.Length)
        {
          int count = (int)LinuxLibc.Write(file, start + written, (UIntPtr)(bytes.Length - written));
          if (count < 0 && Marshal.GetLastWin32Error() == LinuxLibc.ErrorInterrupted)
            continue;
          if (count <= 0)
            throw Failure("saved", "errno=" + Marshal.GetLastWin32Error());
          written += count;
        }
      }
    }
    finally
    {
      LinuxLibc.CloseNoThrow(file);
    }
  }

  private static string DefaultDirectory()
  {
    string data = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
    if (string.IsNullOrEmpty(data) || !Path.IsPathRooted(data))
      data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
    return Path.Combine(data, "TUFReplay", "credentials");
  }

  private static CredentialStoreException Failure(string outcome, string detail) =>
    new CredentialStoreException("The credential file could not be " + outcome + ". " + detail);
}
