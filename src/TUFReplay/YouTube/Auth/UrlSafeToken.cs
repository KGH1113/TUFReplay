using System;
using System.Security.Cryptography;
using System.Text;

namespace TUFReplay.YouTube.Auth;

internal static class UrlSafeToken
{
  /// <summary>256 random bits as 43 characters, which is also a valid PKCE code verifier.</summary>
  public static string Create()
  {
    var bytes = new byte[32];
    using RandomNumberGenerator random = RandomNumberGenerator.Create();
    random.GetBytes(bytes);
    return Encode(bytes);
  }

  /// <summary>PKCE's S256 challenge for a verifier.</summary>
  public static string Challenge(string codeVerifier)
  {
    using SHA256 hash = SHA256.Create();
    return Encode(hash.ComputeHash(Encoding.ASCII.GetBytes(codeVerifier)));
  }

  private static string Encode(byte[] bytes) =>
    Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
