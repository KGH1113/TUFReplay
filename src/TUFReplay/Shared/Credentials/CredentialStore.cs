using System;
using System.Runtime.InteropServices;

namespace TUFReplay.Shared.Credentials;

/// <summary>
/// One secret in the operating system's store or, without a Linux keyring, in memory.
/// A call can wait for the player to answer a system prompt, so never make one on the game thread.
/// </summary>
public interface ICredentialStore
{
  /// <summary>The saved secret, or null when there is none.</summary>
  string Load();
  void Save(string secret);
  void Delete();
}

/// <summary>The operating system refused to read or write a secret, such as a denied Keychain prompt.</summary>
public sealed class CredentialStoreException : Exception
{
  public CredentialStoreException(string message)
    : base(message) { }
}

public static class CredentialStore
{
  // Windows allows 2,560 bytes for one credential. Google's refresh tokens are at most 512.
  internal const int MaximumBytes = 2048;

  /// <summary>Opens the store for <paramref name="account"/>, which names the secret and is not secret itself.</summary>
  public static ICredentialStore Create(string account)
  {
    if (string.IsNullOrWhiteSpace(account))
      throw new ArgumentException("An account name is required.", nameof(account));
    if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
      return new MacKeychainCredentialStore(account);
    if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
      return new WindowsCredentialStore(account);
    return new LinuxCredentialStore(account);
  }
}
