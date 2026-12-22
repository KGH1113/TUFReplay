namespace TUFReplay.YouTube.Auth;

/// <summary>
/// The Google Cloud project TUFReplay signs in and uploads with.
/// <para>
/// To move to another project, such as TUF's own: enable "YouTube Data API v3" there, create an OAuth
/// client of the type "Desktop app", put its client ID here and its secret in .env. Nothing else
/// changes. Links are saved under the client ID, so everyone links their channel once more with the
/// new project.
/// </para>
/// <para>
/// The secret: Google's token service refuses desktop apps without one, even with PKCE and although
/// its documentation calls it optional ("client_secret is missing", checked 2026-12-23). It cannot
/// stay secret in a program people install, and Google does not count on it: PKCE is what protects a
/// sign-in. It still stays out of the repository. The build takes TUFREPLAY_GOOGLE_CLIENT_SECRET from
/// .env and writes the other half of this class to obj/ (see TUFReplay.csproj).
/// </para>
/// </summary>
internal static partial class YouTubeOAuthClient
{
  /// <summary>From Google Cloud Console, Google Auth Platform, Clients. Every sign-in shows it, so it is no secret.</summary>
  public const string ClientId = "878100034467-u9fob8v2mjvjkj40am8p2geja7dl9vtm.apps.googleusercontent.com";

  /// <summary>False in a build without the secret. The companion then does not offer YouTube.</summary>
  public static bool IsComplete => ClientId.Length > 0 && ClientSecret.Length > 0;

  public const string UploadScope = "https://www.googleapis.com/auth/youtube.upload";

  // Only for the linked channel's name and picture. The upload scope cannot read them, and YouTube
  // requires showing which channel an upload goes to. Linking works without it, just without a name.
  public const string ChannelScope = "https://www.googleapis.com/auth/youtube.readonly";
}
