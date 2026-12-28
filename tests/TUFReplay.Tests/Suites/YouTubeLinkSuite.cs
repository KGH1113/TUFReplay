using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;
using TUFReplay.Activity.Migrations;
using TUFReplay.Shared.Credentials;
using TUFReplay.Shared.Database;
using TUFReplay.YouTube;
using TUFReplay.YouTube.Api;
using TUFReplay.YouTube.Auth;
using static TestFixture;

// Linking a YouTube channel: the browser trip, what is kept of it, and taking it back.
internal static class YouTubeLinkSuite
{
  internal static void RunAll(string root)
  {
    TestLinkingKeepsOnlyTheRefreshToken(root);
    TestStrangersCannotAnswerTheSignIn(root);
    TestLinkSurvivesARestart(root);
    TestRefusedSignInsLeaveNothingBehind(root);
    TestSessionOnlyLink(root);
    TestSignInCanBeCancelledAndReopened(root);
    TestTheTabCanTryAgain(root);
    TestSwitchingKeepsTheOldChannelUntilTheEnd(root);
    TestAccessTokensAreRenewedOnce(root);
    TestExpiredLinkCanBeLinkedAgain(root);
    TestUnlinkTakesAccessBack(root);
    TestCredentialStoreTroubleIsReported(root);
    TestBuildWithoutClientIdOffersNothing(root);
  }

  private static void TestLinkingKeepsOnlyTheRefreshToken(string root)
  {
    using var setup = new Setup(root, "youtube-link");
    setup.Link.Start();
    Dictionary<string, string> query = setup.WaitForBrowser();

    Assert(setup.Address.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?"), "Another site was opened.");
    Assert(query["client_id"] == FakeYouTube.ClientId && query["response_type"] == "code", "The request is wrong.");
    Assert(
      query["scope"] == YouTubeOAuthClient.UploadScope + " " + YouTubeOAuthClient.ChannelScope,
      "Other permissions were asked for."
    );
    Assert(query["code_challenge_method"] == "S256" && query["code_challenge"].Length == 43, "PKCE is missing.");
    Assert(query["state"].Length == 43, "The state is too short to be unguessable.");
    Assert(
      query["redirect_uri"].StartsWith("http://127.0.0.1:") && !query["redirect_uri"].EndsWith("/"),
      "The browser would not come back to this computer."
    );
    Assert(setup.Link.Snapshot().Status == YouTubeLinkStatus.Linking, "The sign-in was not shown as running.");

    string page = setup.Answer("&code=4%2Fcode%2Bwith%2Fsigns", korean: false);

    YouTubeLinkSnapshot link = setup.Link.Snapshot();
    Assert(link.Status == YouTubeLinkStatus.Linked && link.ErrorCode == null, "The channel was not linked.");
    Assert(
      link.Channel.Id == "UC-test"
        && link.Channel.Title == "Guhyeon <ADOFAI>"
        && link.Channel.Handle == "@guhyeon"
        && link.Channel.AvatarUrl == "https://yt3.ggpht.com/avatar",
      "The channel's details were not read."
    );
    Assert(setup.Store.Secret == "refresh-secret", "Something other than the refresh token was stored.");
    Assert(!setup.DatabaseText().Contains("refresh-secret"), "The refresh token is in the database.");
    Assert(!setup.Address.Contains(FakeYouTube.ClientSecret), "The client secret went through the browser.");
    Assert(
      page.Contains("data-outcome=\"linked\"") && page.Contains("Guhyeon &lt;ADOFAI&gt;"),
      "The page did not show the channel's name as text."
    );
    Assert(!page.Contains("<ADOFAI>") && !page.Contains("{{"), "The page was not filled in safely.");
    Console.WriteLine("PASS linking a YouTube channel keeps only the refresh token, in the credential store");
  }

  private static void TestStrangersCannotAnswerTheSignIn(string root)
  {
    using var setup = new Setup(root, "youtube-strangers");
    setup.Link.Start();
    Dictionary<string, string> query = setup.WaitForBrowser();
    var address = new Uri(query["redirect_uri"]);
    using var http = new HttpClient();

    // A browser's spare connection never says anything and must not hold up the real one.
    using var silent = new TcpClient();
    silent.Connect(address.Host, address.Port);
    foreach (string request in new[] { "/favicon.ico", "/", "/?code=stolen", "/?state=wrong&code=stolen" })
      Assert(
        http.GetAsync(address.GetLeftPart(UriPartial.Authority) + request).Result.StatusCode == HttpStatusCode.NotFound,
        "A stranger's request was answered: " + request
      );
    Assert(
      setup.Link.Snapshot().Status == YouTubeLinkStatus.Linking && setup.Server.Log.Count == 0,
      "A stranger's request ended the sign-in."
    );

    string page = setup.Answer("&code=4%2Fcode%2Bwith%2Fsigns", korean: true);
    Assert(setup.Link.Snapshot().Status == YouTubeLinkStatus.Linked, "The real answer was no longer accepted.");
    Assert(page.Contains("lang=\"ko\"") && page.Contains("연결했어요"), "A Korean browser got another language.");
    AssertClosed(address, "The address stayed open after the sign-in.");
    Console.WriteLine("PASS only the browser that carries the sign-in's state can finish it");
  }

  private static void TestLinkSurvivesARestart(string root)
  {
    using var setup = new Setup(root, "youtube-restart");
    setup.LinkChannel();

    using YouTubeLink restarted = setup.CreateLink(FakeYouTube.ClientId);
    restarted.Restore();
    int reads = setup.Store.Reads;
    Assert(
      restarted.Snapshot().Status == YouTubeLinkStatus.Linked && restarted.Snapshot().Channel.Handle == "@guhyeon",
      "The link was forgotten."
    );
    Assert(setup.Store.Reads == reads, "Starting the game opened the credential store.");
    Assert(restarted.GetAccessTokenAsync(false, default).Result == "access-1", "The restored link gave no access.");

    using YouTubeLink moved = setup.CreateLink("another-client");
    moved.Restore();
    Assert(moved.Snapshot().Status == YouTubeLinkStatus.Unlinked, "A link of another Google project was used.");
    Console.WriteLine("PASS a linked channel is still linked after a restart, but not with another client ID");
  }

  private static void TestRefusedSignInsLeaveNothingBehind(string root)
  {
    void Check(string name, string answer, string code, bool revokes, Action<FakeYouTube> prepare = null)
    {
      using var setup = new Setup(root, "youtube-refused-" + name);
      prepare?.Invoke(setup.Server);
      setup.Link.Start();
      setup.WaitForBrowser();
      string page = setup.Answer(answer, korean: false);
      YouTubeLinkSnapshot link = setup.Link.Snapshot();
      Assert(
        link.Status == YouTubeLinkStatus.Unlinked && link.ErrorCode == code,
        name + " ended as " + link.Status + ", " + link.ErrorCode
      );
      Assert(setup.Store.Secret == null, name + " left a refresh token behind.");
      Assert(setup.Server.Revoked.Contains("refresh-secret") == revokes, name + " left access behind at Google.");
      Assert(page.Contains("data-outcome=\"failed\""), name + " told the browser that it worked.");
      if (code == YouTubeErrors.PermissionMissing)
        Assert(
          page.Contains("view your YouTube account") && page.Contains("upload videos"),
          "The retry omitted a permission."
        );
    }

    const string code = "&code=4%2Fcode%2Bwith%2Fsigns";
    Check("denied", "&error=access_denied", YouTubeErrors.SignInCancelled, false);
    Check("google", "&error=server_error", YouTubeErrors.SignInFailed, false);
    Check("bad code", "&code=other", YouTubeErrors.SignInFailed, false);
    Check(
      "no upload permission",
      code,
      YouTubeErrors.PermissionMissing,
      true,
      server => server.GrantedScopes = YouTubeOAuthClient.ChannelScope
    );
    Check(
      "no channel permission",
      code,
      YouTubeErrors.PermissionMissing,
      true,
      server => server.GrantedScopes = YouTubeOAuthClient.UploadScope
    );
    Check("no channel", code, YouTubeErrors.ChannelMissing, true, server => server.HasChannel = false);
    Check("no channel ID", code, YouTubeErrors.ChannelMissing, true, server => server.ChannelId = "");
    Check("no channel name", code, YouTubeErrors.ChannelMissing, true, server => server.ChannelTitle = " ");
    Check("offline", code, YouTubeErrors.Offline, false, server => server.Offline = true);
    Console.WriteLine("PASS a sign-in that did not work says why and leaves no access behind");
  }

  private static void TestSessionOnlyLink(string root)
  {
    using var setup = new Setup(root, "youtube-session");
    setup.LinkChannel();
    // An older channel's token may still be in the keyring when it becomes unavailable.
    setup.Store.Refuses = true;
    setup.Server.RefreshToken = "session-token";
    setup.Server.ChannelId = "UC-second";
    using YouTubeLink session = setup.CreateLink(FakeYouTube.ClientId, new LinuxCredentialStore(setup.Store));
    session.Restore();
    Assert(
      CodeOf(() => session.GetAccessTokenAsync(false, default).Wait()) == YouTubeErrors.LinkExpired,
      "An unavailable keyring did not offer a new sign-in."
    );
    setup.LinkChannel(session);
    Assert(
      session.IsUsable
        && session.ChannelId == "UC-second"
        && session.GetAccessTokenAsync(true, default).Result == "access-1",
      "The in-memory token could not renew the new link."
    );
    Assert(
      setup.Store.Secret == "refresh-secret" && !setup.DatabaseText().Contains("session-token"),
      "The token was saved."
    );
    using YouTubeLink restarted = setup.CreateLink(FakeYouTube.ClientId);
    restarted.Restore();
    Assert(restarted.Snapshot().Status == YouTubeLinkStatus.Unlinked, "A session link was restored with an old token.");
    session.Unlink();
    session.Work.Wait();
    Assert(setup.Server.Revoked.SequenceEqual(new[] { "session-token" }), "Unlinking revoked the wrong token.");
    Console.WriteLine("PASS a Linux session link can renew and unlink but must be authorized again after restart");
  }

  private static void TestSignInCanBeCancelledAndReopened(string root)
  {
    using var setup = new Setup(root, "youtube-cancel");
    setup.Link.Start();
    Dictionary<string, string> query = setup.WaitForBrowser();
    string first = setup.Address;
    setup.Link.Start();
    Assert(setup.Opened.Count == 2 && setup.Address == first, "Opening the page again started another sign-in.");

    YouTubeLinkSnapshot cancelled = setup.Link.Cancel();
    Assert(
      cancelled.Status == YouTubeLinkStatus.Unlinked && cancelled.ErrorCode == null,
      "Cancelling was shown as an error."
    );
    setup.Link.Work.Wait();
    Assert(setup.Link.Snapshot().ErrorCode == null, "The cancelled sign-in reported an error afterwards.");
    AssertClosed(new Uri(query["redirect_uri"]), "A cancelled sign-in still listened.");

    setup.LinkChannel();
    Assert(setup.Address != first, "The next sign-in reused the cancelled one's secrets.");
    Console.WriteLine("PASS a sign-in can be opened again and cancelled");
  }

  private static void TestTheTabCanTryAgain(string root)
  {
    using var setup = new Setup(root, "youtube-try-again");
    setup.Link.Start();
    Dictionary<string, string> query = setup.WaitForBrowser();
    string page = setup.Answer("&error=access_denied", korean: false);
    string link =
      query["redirect_uri"] + System.Text.RegularExpressions.Regex.Match(page, "href=\"(/[^\"]+)\"").Groups[1];
    Assert(setup.Link.Snapshot().Status == YouTubeLinkStatus.Unlinked, "Trying again was not left to the person.");

    using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
    HttpResponseMessage retry = http.GetAsync(link).Result;
    string next = retry.Headers.Location?.AbsoluteUri;
    Assert(retry.StatusCode == HttpStatusCode.Found && next != null, "The tab was not sent back to Google.");
    Assert(
      next != setup.Address && setup.Opened.Count == 1,
      "The retry reused the old sign-in or opened a second tab."
    );
    Assert(setup.Link.Snapshot().Status == YouTubeLinkStatus.Linking, "The companion did not notice the retry.");

    // The tab goes through Google's page, this time all the way.
    setup.Opened.Clear();
    setup.Opened.Add(next);
    setup.Answer("&code=4%2Fcode%2Bwith%2Fsigns", korean: false);
    Assert(setup.Link.Snapshot().Status == YouTubeLinkStatus.Linked, "The retry could not finish.");
    Console.WriteLine("PASS the browser tab can go back to Google after a sign-in that did not work");
  }

  private static void TestSwitchingKeepsTheOldChannelUntilTheEnd(string root)
  {
    using var setup = new Setup(root, "youtube-switch");
    setup.LinkChannel();
    setup.Server.ChannelTitle = "Second channel";
    setup.Server.RefreshToken = "second-secret";

    setup.Opened.Clear();
    YouTubeLinkSnapshot switching = setup.Link.Start();
    Assert(
      switching.Status == YouTubeLinkStatus.Linking && switching.Channel.Title == "Guhyeon <ADOFAI>",
      "The linked channel disappeared while choosing another."
    );
    Assert(setup.Link.GetAccessTokenAsync(false, default).Result == "access-0", "The linked channel stopped working.");
    setup.Link.Cancel();
    setup.Link.Work.Wait();
    Assert(setup.Link.Snapshot().Status == YouTubeLinkStatus.Linked, "Cancelling the change unlinked the channel.");

    setup.Opened.Clear();
    setup.Link.Start();
    setup.Server.HasChannel = false;
    setup.Answer("&code=4%2Fcode%2Bwith%2Fsigns", korean: false);
    YouTubeLinkSnapshot failed = setup.Link.Snapshot();
    Assert(
      failed.Status == YouTubeLinkStatus.Linked && failed.ErrorCode == YouTubeErrors.ChannelMissing,
      "A change that failed ended as " + failed.Status + ", " + failed.ErrorCode
    );
    Assert(setup.Store.Secret == "refresh-secret", "A change that failed replaced the link.");
    Assert(setup.Server.Revoked.Count == 0, "Taking back the new access could have ended the old link too.");

    setup.Server.HasChannel = true;
    setup.LinkChannel();
    Assert(
      setup.Link.Snapshot().Channel.Title == "Second channel" && setup.Store.Secret == "second-secret",
      "The other channel was not linked."
    );
    Console.WriteLine("PASS changing the channel keeps the linked one until the new one works");
  }

  private static void TestAccessTokensAreRenewedOnce(string root)
  {
    using var setup = new Setup(root, "youtube-tokens");
    setup.LinkChannel();
    Assert(setup.Link.GetAccessTokenAsync(false, default).Result == "access-0", "A fresh token was not used.");
    Assert(setup.Server.Refreshes == 0, "A token that was still good was renewed.");

    using YouTubeLink restarted = setup.CreateLink(FakeYouTube.ClientId);
    restarted.Restore();
    string[] tokens = Task.WhenAll(
      Enumerable.Range(0, 20).Select(_ => restarted.GetAccessTokenAsync(false, default))
    ).Result;
    Assert(
      tokens.All(token => token == "access-1") && setup.Server.Refreshes == 1,
      "One token was renewed many times."
    );
    Assert(restarted.GetAccessTokenAsync(true, default).Result == "access-2", "A refused token was used again.");
    setup.Server.RefreshedScopes = YouTubeOAuthClient.UploadScope;
    Assert(
      CodeOf(() => restarted.GetAccessTokenAsync(true, default).Wait()) == YouTubeErrors.PermissionMissing
        && !restarted.IsUsable,
      "A token with reduced permissions was accepted."
    );
    Console.WriteLine("PASS access tokens are renewed when needed, once for everyone");
  }

  private static void TestExpiredLinkCanBeLinkedAgain(string root)
  {
    using var setup = new Setup(root, "youtube-expired");
    setup.LinkChannel();
    using YouTubeLink restarted = setup.CreateLink(FakeYouTube.ClientId);
    restarted.Restore();
    setup.Server.AccessLost = true;
    Assert(
      CodeOf(() => restarted.GetAccessTokenAsync(false, default).Wait()) == YouTubeErrors.LinkExpired,
      "Wrong code."
    );
    Assert(
      restarted.Snapshot().Status == YouTubeLinkStatus.Expired && restarted.Snapshot().Channel.Handle == "@guhyeon",
      "The expired link did not say which channel it was."
    );
    Assert(setup.Store.Secret == null, "A refresh token that no longer works was kept.");

    using YouTubeLink later = setup.CreateLink(FakeYouTube.ClientId);
    later.Restore();
    Assert(later.Snapshot().Status == YouTubeLinkStatus.Expired, "The link looked fine again after a restart.");

    setup.Server.AccessLost = false;
    setup.LinkChannel(later);
    Assert(later.Snapshot().Status == YouTubeLinkStatus.Linked, "The channel could not be linked again.");
    Console.WriteLine("PASS a link that Google ended is noticed and can be linked again");
  }

  private static void TestUnlinkTakesAccessBack(string root)
  {
    using var setup = new Setup(root, "youtube-unlink");
    setup.LinkChannel();
    setup.Server.Offline = true;
    Assert(setup.Link.Unlink().Status == YouTubeLinkStatus.Unlinking, "Unlinking was not shown.");
    setup.Link.Work.Wait();
    YouTubeLinkSnapshot offline = setup.Link.Snapshot();
    Assert(
      offline.Status == YouTubeLinkStatus.Linked && offline.ErrorCode == YouTubeErrors.Offline,
      "Unlinking without a connection pretended to work."
    );
    Assert(setup.Store.Secret == "refresh-secret", "The access that is still open was forgotten.");

    setup.Server.Offline = false;
    setup.Link.Unlink();
    setup.Link.Work.Wait();
    Assert(setup.Server.Revoked.SequenceEqual(new[] { "refresh-secret" }), "Google was not told.");
    Assert(setup.Store.Secret == null && setup.Link.Snapshot().Channel == null, "The channel was not forgotten.");
    using YouTubeLink restarted = setup.CreateLink(FakeYouTube.ClientId);
    restarted.Restore();
    Assert(restarted.Snapshot().Status == YouTubeLinkStatus.Unlinked, "The channel came back after a restart.");
    Console.WriteLine("PASS unlinking takes the access back at Google, or says that it could not");
  }

  private static void TestCredentialStoreTroubleIsReported(string root)
  {
    using var setup = new Setup(root, "youtube-credentials");
    setup.Store.Refuses = true;
    setup.LinkChannel();
    YouTubeLinkSnapshot link = setup.Link.Snapshot();
    Assert(
      link.Status == YouTubeLinkStatus.Unlinked && link.ErrorCode == YouTubeErrors.CredentialsUnavailable,
      "A refused Keychain prompt ended as " + link.Status + ", " + link.ErrorCode
    );
    Assert(setup.Server.Revoked.Contains("refresh-secret"), "Access that could not be kept was left at Google.");
    Console.WriteLine("PASS a refused credential store is reported and leaves no access behind");
  }

  private static void TestBuildWithoutClientIdOffersNothing(string root)
  {
    using var setup = new Setup(root, "youtube-unavailable");
    using YouTubeLink link = setup.CreateLink(null);
    link.Restore();
    Assert(!link.Snapshot().Available, "A build without a client ID offered to link.");
    Assert(CodeOf(() => link.Start()) == YouTubeErrors.Unavailable && setup.Opened.Count == 0, "A page was opened.");
    Console.WriteLine("PASS a build without a client ID says that it cannot upload");
  }

  private static void AssertClosed(Uri address, string message)
  {
    // The answer to the browser goes out just before the listener closes.
    for (int tries = 0; tries < 200; tries++)
    {
      using var client = new TcpClient();
      try
      {
        client.Connect(address.Host, address.Port);
      }
      catch (SocketException)
      {
        return;
      }
      Thread.Sleep(10);
    }
    throw new InvalidOperationException(message);
  }

  internal static string CodeOf(Action action)
  {
    try
    {
      action();
      return null;
    }
    catch (AggregateException exception) when (exception.InnerException is YouTubeException inner)
    {
      return inner.Code;
    }
    catch (YouTubeException exception)
    {
      return exception.Code;
    }
  }

  internal sealed class MemoryStore : ICredentialStore
  {
    public string Secret;
    public int Reads;
    public bool Refuses;

    public string Load()
    {
      Reads++;
      return Refuses ? throw new CredentialStoreException("The prompt was denied.") : Secret;
    }

    public void Save(string secret) =>
      Secret = Refuses ? throw new CredentialStoreException("The prompt was denied.") : secret;

    public void Delete() => Secret = null;
  }

  internal sealed class Setup : IDisposable
  {
    private readonly string _path;
    public readonly FakeYouTube Server = new();
    public readonly MemoryStore Store = new();
    public readonly List<string> Opened = new();
    public readonly YouTubeLink Link;
    private readonly Lazy<HttpClient> _http;

    public Setup(string root, string name)
    {
      _path = Path.Combine(root, name + ".sqlite");
      ActivityDatabaseSuite.SetDatabasePath(_path);
      using (SqliteConnection connection = Database.OpenConnection())
        ActivitySchema.Ensure(connection);
      _http = Server.CreateClient();
      Link = CreateLink(FakeYouTube.ClientId);
    }

    public string Address => Opened[^1];
    public IYouTubeApi Api => new YouTubeApi(_http);

    public YouTubeLink CreateLink(string clientId, ICredentialStore store = null)
    {
      var oauth = new GoogleOAuthApi(_http, clientId, FakeYouTube.ClientSecret);
      return new YouTubeLink(
        clientId,
        oauth,
        new YouTubeApi(_http),
        new YouTubeAccess(store ?? Store, oauth),
        address =>
        {
          lock (Opened)
            Opened.Add(address);
        }
      );
    }

    public Dictionary<string, string> WaitForBrowser()
    {
      int before = Opened.Count;
      for (int tries = 0; tries < 500 && Opened.Count == 0; tries++)
        Thread.Sleep(10);
      Assert(Opened.Count > 0, "No browser was opened. before=" + before);
      Dictionary<string, string> query = new Uri(Address)
        .Query.TrimStart('?')
        .Split('&')
        .Select(pair => pair.Split('=', 2))
        .ToDictionary(pair => pair[0], pair => Uri.UnescapeDataString(pair[1]));
      Server.ExpectedChallenge = query["code_challenge"];
      return query;
    }

    /// <summary>Comes back from Google's page like a browser does, and returns what it is shown.</summary>
    public string Answer(string outcome, bool korean, YouTubeLink link = null)
    {
      Dictionary<string, string> query = WaitForBrowser();
      using var http = new HttpClient();
      http.DefaultRequestHeaders.AcceptLanguage.ParseAdd(korean ? "ko-KR,ko;q=0.9,en;q=0.8" : "en-US,en;q=0.9");
      string page = http.GetStringAsync(query["redirect_uri"] + "/?state=" + query["state"] + outcome).Result;
      (link ?? Link).Work.Wait();
      return page;
    }

    public void LinkChannel(YouTubeLink link = null)
    {
      Opened.Clear();
      (link ?? Link).Start();
      Answer("&code=4%2Fcode%2Bwith%2Fsigns", korean: false, link);
    }

    public string DatabaseText()
    {
      using (SqliteConnection connection = Database.OpenConnection())
      using (SqliteCommand command = connection.CreateCommand())
      {
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        command.ExecuteNonQuery();
      }
      return System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(_path));
    }

    public void Dispose() => Link.Dispose();
  }
}
