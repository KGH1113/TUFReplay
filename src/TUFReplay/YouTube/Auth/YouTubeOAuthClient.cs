namespace TUFReplay.YouTube.Auth;

/// <summary>
/// The Google Cloud project TUFReplay signs in and uploads with.
/// <para>
/// To move to another project, such as TUF's own: enable "YouTube Data API v3" there, create an OAuth
/// client of the type "Desktop app", and put its client ID here. Nothing else changes. Links are
/// saved under the client ID, so everyone links their channel once more with the new project.
/// </para>
/// </summary>
internal static class YouTubeOAuthClient
{
  // TODO: Google Cloud Console > Google Auth Platform > Clients. Not a secret: every sign-in shows it.
  // While it is empty, the companion says that this build cannot upload.
  public const string ClientId = "";

  public const string UploadScope = "https://www.googleapis.com/auth/youtube.upload";

  // Only for the linked channel's name and picture. The upload scope cannot read them, and YouTube
  // requires showing which channel an upload goes to. Linking works without it, just without a name.
  public const string ChannelScope = "https://www.googleapis.com/auth/youtube.readonly";
}
