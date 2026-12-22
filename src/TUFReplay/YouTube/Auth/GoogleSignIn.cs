using System;
using System.Threading;
using System.Threading.Tasks;

namespace TUFReplay.YouTube.Auth;

/// <summary>
/// One trip through Google's sign-in page: the address to open, the browser coming back to this
/// computer, and the tokens for the code it brings. The state ties the answer to this trip, and the
/// PKCE verifier, which never leaves the mod before the exchange, makes a stolen code useless.
/// </summary>
internal sealed class GoogleSignIn : IDisposable
{
  private const string AuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth";
  private static readonly TimeSpan TimeLimit = TimeSpan.FromMinutes(10);

  private readonly IGoogleOAuthApi _api;
  private readonly LoopbackCallbackListener _listener = new LoopbackCallbackListener();
  private readonly CancellationTokenSource _limit = new CancellationTokenSource(TimeLimit);
  private readonly string _state = UrlSafeToken.Create();
  private readonly string _codeVerifier = UrlSafeToken.Create();

  public GoogleSignIn(IGoogleOAuthApi api, string clientId, params string[] scopes)
  {
    _api = api;
    Cancellation = _limit.Token;
    Address =
      AuthorizeUrl
      + "?response_type=code&client_id="
      + Uri.EscapeDataString(clientId)
      + "&redirect_uri="
      + Uri.EscapeDataString(_listener.Address)
      + "&scope="
      + Uri.EscapeDataString(string.Join(" ", scopes))
      + "&state="
      + _state
      + "&code_challenge_method=S256&code_challenge="
      + UrlSafeToken.Challenge(_codeVerifier)
      // Without this, Google skips the account choice for people signed in to a single account.
      + "&prompt=select_account";
  }

  /// <summary>Google's page for this trip.</summary>
  public string Address { get; }

  /// <summary>Ends when the trip is cancelled or takes too long.</summary>
  public CancellationToken Cancellation { get; }

  public Task<BrowserRequest> WaitForBrowserAsync() => _listener.WaitAsync(_state, Cancellation);

  public Task<GoogleTokens> ExchangeAsync(BrowserRequest browser) =>
    _api.ExchangeCodeAsync(browser.Code, _codeVerifier, _listener.Address, Cancellation);

  /// <summary>
  /// A link for the page the browser shows after a trip that led nowhere, and the wait for someone to
  /// press it. It works once.
  /// </summary>
  public Task<BrowserRequest> OfferRetry(out string link, CancellationToken cancellation)
  {
    string key = UrlSafeToken.Create();
    link = "/?state=" + key;
    return _listener.WaitAsync(key, cancellation);
  }

  public void Cancel()
  {
    try
    {
      _limit.Cancel();
    }
    catch (ObjectDisposedException) { }
  }

  public void Dispose()
  {
    _listener.Dispose();
    _limit.Dispose();
  }
}
