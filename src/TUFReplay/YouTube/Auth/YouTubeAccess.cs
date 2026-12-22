using System;
using System.Threading;
using System.Threading.Tasks;
using TUFReplay.Shared.Credentials;

namespace TUFReplay.YouTube.Auth;

/// <summary>
/// TUFReplay's access to one YouTube channel. The refresh token stays in the operating system's
/// credential store. The access token it buys lasts about an hour and is only ever held in memory.
/// Call it off the game thread: the store can wait for the player to answer a system prompt.
/// </summary>
internal sealed class YouTubeAccess
{
  private static readonly TimeSpan RenewBefore = TimeSpan.FromMinutes(2);

  private readonly ICredentialStore _store;
  private readonly IGoogleOAuthApi _api;

  // One request at a time, so two uploads' worth of callers never renew the same token twice.
  private readonly SemaphoreSlim _turn = new SemaphoreSlim(1, 1);
  private GoogleTokens _tokens;

  public YouTubeAccess(ICredentialStore store, IGoogleOAuthApi api)
  {
    _store = store;
    _api = api;
  }

  public Task KeepAsync(GoogleTokens tokens, CancellationToken cancellation) =>
    InTurnAsync(
      () =>
      {
        Save(tokens.RefreshToken);
        _tokens = tokens;
        return Task.FromResult(true);
      },
      cancellation
    );

  /// <summary>An access token. <paramref name="renew"/> replaces one that YouTube just refused.</summary>
  public Task<string> GetTokenAsync(bool renew, CancellationToken cancellation) =>
    InTurnAsync(
      async () =>
      {
        if (!renew && _tokens != null && DateTimeOffset.UtcNow < _tokens.ExpiresAt - RenewBefore)
          return _tokens.AccessToken;
        string refreshToken = Load();
        if (refreshToken == null)
          throw new YouTubeException(YouTubeErrors.LinkExpired, "The saved link is missing from this computer.");
        try
        {
          _tokens = await _api.RefreshAsync(refreshToken, cancellation).ConfigureAwait(false);
        }
        catch (GoogleOAuthException exception) when (exception.AccessLost)
        {
          Forget();
          throw new YouTubeException(YouTubeErrors.LinkExpired, exception.Message, exception);
        }
        if (_tokens.RefreshToken != null)
          Save(_tokens.RefreshToken);
        return _tokens.AccessToken;
      },
      cancellation
    );

  /// <summary>Takes the access back at Google, then forgets it here. Keeps it when Google cannot be reached.</summary>
  public Task RevokeAsync(CancellationToken cancellation) =>
    InTurnAsync(
      async () =>
      {
        string refreshToken = Load();
        if (refreshToken != null)
          await _api.RevokeAsync(refreshToken, cancellation).ConfigureAwait(false);
        Forget();
        return true;
      },
      cancellation
    );

  private async Task<T> InTurnAsync<T>(Func<Task<T>> action, CancellationToken cancellation)
  {
    await _turn.WaitAsync(cancellation).ConfigureAwait(false);
    try
    {
      return await action().ConfigureAwait(false);
    }
    catch (CredentialStoreException exception)
    {
      throw new YouTubeException(YouTubeErrors.CredentialsUnavailable, exception.Message, exception);
    }
    finally
    {
      _turn.Release();
    }
  }

  private string Load() => _store.Load();

  private void Save(string refreshToken) => _store.Save(refreshToken);

  private void Forget()
  {
    _tokens = null;
    _store.Delete();
  }
}
