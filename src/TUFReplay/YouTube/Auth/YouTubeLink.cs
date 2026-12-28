using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using TUFReplay.YouTube.Api;
using TUFReplay.YouTube.Models;
using TUFReplay.YouTube.Repositories;

namespace TUFReplay.YouTube.Auth;

internal static class YouTubeLinkStatus
{
  public const string Unlinked = "unlinked";
  public const string Linking = "linking";
  public const string Linked = "linked";
  public const string Expired = "expired";
  public const string Unlinking = "unlinking";
}

internal sealed class YouTubeLinkSnapshot
{
  public bool Available;
  public string Status;

  /// <summary>Also set while linking, when that replaces a channel. That one works until then.</summary>
  public YouTubeChannelRecord Channel;
  public string ErrorCode;
  public string Message;
}

/// <summary>
/// The YouTube channel TUFReplay uploads to: linking it in the browser, noticing when Google ended
/// the link, and unlinking it. Everything slow runs on the thread pool; <see cref="Changed"/> tells
/// about each step.
/// </summary>
internal sealed class YouTubeLink : IDisposable
{
  private static readonly TimeSpan RetryTimeLimit = TimeSpan.FromMinutes(10);

  private readonly object _gate = new object();

  // Held while a change is told, so that the last one told is always the last one made.
  private readonly object _telling = new object();
  private readonly CancellationTokenSource _closing = new CancellationTokenSource();
  private readonly string _clientId;
  private readonly IGoogleOAuthApi _oauth;
  private readonly IYouTubeApi _youTube;
  private readonly YouTubeAccess _access;
  private readonly Action<string> _openBrowser;

  private YouTubeChannelRecord _channel;
  private bool _expired;
  private bool _unlinking;
  private GoogleSignIn _signIn;
  private string _errorCode;
  private string _message;

  public event Action<YouTubeLinkSnapshot> Changed;

  /// <summary>The sign-in or unlink that is running, or the last one.</summary>
  internal Task Work { get; private set; } = Task.CompletedTask;

  /// <param name="clientId">The Google client to link with, or null when this build has no complete one.</param>
  public YouTubeLink(
    string clientId,
    IGoogleOAuthApi oauth,
    IYouTubeApi youTube,
    YouTubeAccess access,
    Action<string> openBrowser
  )
  {
    _clientId = clientId;
    _oauth = oauth;
    _youTube = youTube;
    _access = access;
    _openBrowser = openBrowser;
  }

  public bool Available => !string.IsNullOrEmpty(_clientId);

  /// <summary>The linked channel's ID; null when nothing is linked or the channel is not known.</summary>
  public string ChannelId
  {
    get
    {
      lock (_gate)
        return _channel?.Id;
    }
  }

  /// <summary>Whether something is linked and Google accepted it the last time it was asked.</summary>
  public bool IsUsable
  {
    get
    {
      lock (_gate)
        return HasAccess;
    }
  }

  // Holds _gate.
  private bool HasAccess => _channel != null && !_expired && !_unlinking;

  public YouTubeLinkSnapshot Snapshot()
  {
    lock (_gate)
      return new YouTubeLinkSnapshot
      {
        Available = Available,
        Status =
          _unlinking ? YouTubeLinkStatus.Unlinking
          : _signIn != null ? YouTubeLinkStatus.Linking
          : _channel == null ? YouTubeLinkStatus.Unlinked
          : _expired ? YouTubeLinkStatus.Expired
          : YouTubeLinkStatus.Linked,
        Channel = _channel,
        ErrorCode = _errorCode,
        Message = _message,
      };
  }

  /// <summary>Reads the saved link. The credential store stays closed until something needs access.</summary>
  public void Restore()
  {
    if (!Available)
      return;
    lock (_gate)
    {
      _channel = YouTubeRepository.LoadChannel(_clientId);
      _expired = _channel != null && (_channel.Expired || !_channel.Identified);
    }
  }

  /// <summary>Whether what is known about the linked channel was read before <paramref name="time"/>.</summary>
  public bool IsChannelOlderThan(DateTime time) => Available && YouTubeRepository.IsChannelOlderThan(_clientId, time);

  /// <summary>Takes over what YouTube says about the linked channel now.</summary>
  /// <param name="known">The channel as it was when YouTube was asked.</param>
  public void Refresh(YouTubeChannelRecord known, YouTubeChannelRecord current)
  {
    if (current?.Identified != true || current.Id != known?.Id)
    {
      MarkExpired(known);
      return;
    }
    lock (_gate)
    {
      // In the meantime it was unlinked, or another one took its place.
      if (_channel != known || !HasAccess)
        return;
      YouTubeRepository.RefreshChannel(_clientId, current);
      _channel = current;
    }
    if (!known.LooksLike(current))
      Notify();
  }

  /// <summary>
  /// Forgets a channel that was read before <paramref name="time"/>. Uploads need a new link
  /// once the destination can no longer be shown.
  /// </summary>
  public void ForgetOlderThan(DateTime time)
  {
    lock (_gate)
    {
      if (!YouTubeRepository.ForgetChannelsOlderThan(_clientId, time) || _access.SessionOnly)
        return;
      Restore();
    }
    Notify();
  }

  /// <summary>
  /// Opens Google's sign-in page; while one is open, opens the same page again. A channel that is
  /// already linked stays linked until another one takes its place.
  /// </summary>
  public YouTubeLinkSnapshot Start()
  {
    string address;
    lock (_gate)
    {
      if (!Available)
        throw new YouTubeException(YouTubeErrors.Unavailable, "This build has no Google OAuth client.");
      address = BeginSignIn();
    }
    if (address != null)
      _openBrowser(address);
    return Notify();
  }

  public YouTubeLinkSnapshot Cancel()
  {
    CancelSignIn();
    return Notify();
  }

  /// <summary>
  /// Removes TUFReplay's access at Google and forgets the channel and its videos' links. When Google
  /// cannot be reached the link stays, so access is never left behind without a way to remove it.
  /// </summary>
  public YouTubeLinkSnapshot Unlink()
  {
    CancelSignIn();
    lock (_gate)
      if (_channel != null && !_unlinking)
      {
        _unlinking = true;
        Work = Task.Run(UnlinkAsync);
      }
    return Notify();
  }

  public async Task<string> GetAccessTokenAsync(bool renew, CancellationToken cancellation)
  {
    YouTubeChannelRecord known;
    lock (_gate)
    {
      if (!HasAccess)
        throw new YouTubeException(
          _expired ? YouTubeErrors.LinkExpired : YouTubeErrors.NotLinked,
          "Link a YouTube channel first."
        );
      known = _channel;
    }
    try
    {
      bool sessionOnly = _access.SessionOnly;
      string token = await _access.GetTokenAsync(renew, cancellation).ConfigureAwait(false);
      // A replacement refresh token may have arrived while the keyring was unavailable.
      if (!sessionOnly && _access.SessionOnly)
        lock (_gate)
          if (_channel == known)
            YouTubeRepository.ForgetChannel(_clientId);
      return token;
    }
    catch (YouTubeException exception)
      when (exception.Code is YouTubeErrors.LinkExpired or YouTubeErrors.PermissionMissing)
    {
      MarkExpired(known);
      throw;
    }
  }

  /// <summary>Google or YouTube no longer accepts the link.</summary>
  public void MarkExpired(YouTubeChannelRecord known = null)
  {
    lock (_gate)
    {
      if (!HasAccess || (known != null && known != _channel))
        return;
      YouTubeRepository.MarkChannelExpired(_clientId);
      _expired = true;
    }
    Main.Instance?.Log("[YouTube] The link expired.");
    Notify();
  }

  // Holds _gate. The page of the running sign-in, or of a new one; null when none can start now.
  private string BeginSignIn()
  {
    if (_unlinking || _closing.IsCancellationRequested)
      return null;
    if (_signIn == null)
    {
      var signIn = new GoogleSignIn(_oauth, _clientId, YouTubeOAuthClient.UploadScope, YouTubeOAuthClient.ChannelScope);
      _signIn = signIn;
      _errorCode = _message = null;
      Work = Task.Run(() => SignInAsync(signIn));
    }
    return _signIn.Address;
  }

  private void CancelSignIn()
  {
    GoogleSignIn signIn;
    lock (_gate)
    {
      signIn = _signIn;
      _signIn = null;
      _errorCode = _message = null;
    }
    signIn?.Cancel();
  }

  private async Task SignInAsync(GoogleSignIn signIn)
  {
    BrowserRequest browser;
    try
    {
      browser = await signIn.WaitForBrowserAsync().ConfigureAwait(false);
    }
    catch (Exception exception)
    {
      Fail(signIn, Describe(exception, signIn.Cancellation));
      signIn.Dispose();
      return;
    }

    try
    {
      YouTubeChannelRecord channel = await AcceptAsync(signIn, browser).ConfigureAwait(false);
      Main.Instance?.Log("[YouTube] A channel was linked.");
      Notify();
      await browser.ShowAsync(SignInPage.Linked(channel.Title, browser.PrefersKorean)).ConfigureAwait(false);
      browser.Dispose();
      signIn.Dispose();
    }
    catch (Exception exception)
    {
      YouTubeException failure = Describe(exception, signIn.Cancellation);
      string shown = Fail(signIn, failure) ? failure.Code : YouTubeErrors.SignInCancelled;
      // Not part of Work: the companion can already go on, whatever happens to the tab.
      _ = OfferRetryAsync(signIn, browser, shown);
    }
  }

  private async Task<YouTubeChannelRecord> AcceptAsync(GoogleSignIn signIn, BrowserRequest browser)
  {
    if (browser.Code == null)
      throw browser.Error == "access_denied"
        ? new YouTubeException(YouTubeErrors.SignInCancelled, "The person did not allow access.")
        : new YouTubeException(YouTubeErrors.SignInFailed, "Google answered: " + browser.Error);

    GoogleTokens tokens = await signIn.ExchangeAsync(browser).ConfigureAwait(false);
    YouTubeChannelRecord channel;
    try
    {
      if (!tokens.HasRequiredScopes)
        throw new YouTubeException(YouTubeErrors.PermissionMissing, "Both YouTube permissions are required.");
      if (string.IsNullOrEmpty(tokens.RefreshToken))
        throw new YouTubeException(YouTubeErrors.SignInFailed, "Google gave no lasting access.");
      channel = await _youTube.GetOwnChannelAsync(tokens.AccessToken, signIn.Cancellation).ConfigureAwait(false);
      if (channel?.Identified != true)
        throw new YouTubeException(
          YouTubeErrors.ChannelMissing,
          "YouTube did not identify a channel for this account."
        );
      signIn.Cancellation.ThrowIfCancellationRequested();
      // From here on this link counts. It takes the place of the saved one, which a cancel that
      // comes too late could not bring back.
      await _access.KeepAsync(tokens, CancellationToken.None).ConfigureAwait(false);
    }
    catch
    {
      await RevokeUnusedAsync(tokens).ConfigureAwait(false);
      throw;
    }

    lock (_gate)
    {
      // Never pair this channel with an older token that might still be in a locked keyring.
      if (_access.SessionOnly)
        YouTubeRepository.ForgetChannel(_clientId);
      else
        YouTubeRepository.SaveChannel(_clientId, channel);
      if (_signIn == signIn)
        _signIn = null;
      _channel = channel;
      _expired = false;
      _errorCode = _message = null;
    }
    return channel;
  }

  // Nothing was linked, so do not leave access behind that nobody can see in TUFReplay. Google takes
  // back everything an account gave to TUFReplay at once, though. While a channel is linked, it may
  // belong to the same account, and then this would end that link too.
  private async Task RevokeUnusedAsync(GoogleTokens tokens)
  {
    lock (_gate)
      if (HasAccess)
        return;
    try
    {
      await _oauth.RevokeAsync(tokens.RefreshToken ?? tokens.AccessToken, CancellationToken.None).ConfigureAwait(false);
    }
    catch (Exception exception)
    {
      Main.Instance?.Log("[YouTube] Could not take back an unused sign-in: " + exception.Message);
    }
  }

  /// <summary>False when the person cancelled, which already set what the companion should show.</summary>
  private bool Fail(GoogleSignIn signIn, YouTubeException failure)
  {
    lock (_gate)
    {
      if (_signIn != signIn)
        return false;
      _signIn = null;
      _errorCode = failure.Code;
      _message = failure.Message;
    }
    Main.Instance?.Log("[YouTube] Linking stopped. code=" + failure.Code + ", detail=" + failure.Message);
    Notify();
    return true;
  }

  /// <summary>Tells the tab what went wrong and lets it go back to Google from right there.</summary>
  private async Task OfferRetryAsync(GoogleSignIn signIn, BrowserRequest browser, string errorCode)
  {
    using var limit = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
    limit.CancelAfter(RetryTimeLimit);
    try
    {
      Task<BrowserRequest> pressed = signIn.OfferRetry(out string link, limit.Token);
      await browser.ShowAsync(SignInPage.Failed(errorCode, link, browser.PrefersKorean)).ConfigureAwait(false);
      browser.Dispose();
      using BrowserRequest retry = await pressed.ConfigureAwait(false);
      string address;
      lock (_gate)
        address = BeginSignIn();
      if (address == null)
        return;
      Notify();
      await retry.RedirectAsync(address).ConfigureAwait(false);
    }
    catch (OperationCanceledException)
    {
      // Nobody pressed it.
    }
    catch (Exception exception)
    {
      Main.Instance?.LogException("YouTube/Retry", exception);
    }
    finally
    {
      signIn.Dispose();
    }
  }

  private async Task UnlinkAsync()
  {
    YouTubeException failure = null;
    try
    {
      await _access.RevokeAsync(CancellationToken.None).ConfigureAwait(false);
      YouTubeRepository.Forget(_clientId);
    }
    catch (Exception exception)
    {
      failure = Describe(exception, CancellationToken.None);
    }
    lock (_gate)
    {
      _unlinking = false;
      _errorCode = failure?.Code;
      _message = failure?.Message;
      if (failure == null)
      {
        _channel = null;
        _expired = false;
      }
    }
    Main.Instance?.Log(
      failure == null
        ? "[YouTube] The channel was unlinked."
        : "[YouTube] Unlinking failed. code=" + failure.Code + ", detail=" + failure.Message
    );
    Notify();
  }

  private static YouTubeException Describe(Exception exception, CancellationToken signIn)
  {
    switch (exception)
    {
      case YouTubeException known:
        return known;
      case YouTubeApiException refused:
        return refused.Describe();
      case OperationCanceledException _ when signIn.IsCancellationRequested:
        return new YouTubeException(YouTubeErrors.SignInTimedOut, "The sign-in was not finished in time.", exception);
      // Without a cancelled sign-in, a request ran into its own time limit.
      case OperationCanceledException _:
      case HttpRequestException _:
        return new YouTubeException(YouTubeErrors.Offline, exception.Message, exception);
      default:
        return new YouTubeException(YouTubeErrors.SignInFailed, exception.Message, exception);
    }
  }

  private YouTubeLinkSnapshot Notify()
  {
    lock (_telling)
    {
      YouTubeLinkSnapshot snapshot = Snapshot();
      Changed?.Invoke(snapshot);
      return snapshot;
    }
  }

  public void Dispose()
  {
    _closing.Cancel();
    CancelSignIn();
  }
}
