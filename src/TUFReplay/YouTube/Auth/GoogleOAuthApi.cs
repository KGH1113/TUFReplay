using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TUFReplay.YouTube.Api;

namespace TUFReplay.YouTube.Auth;

internal sealed class GoogleTokens
{
  public string AccessToken;
  public DateTimeOffset ExpiresAt;

  /// <summary>Null when Google keeps the current one, as it does for a refresh.</summary>
  public string RefreshToken;

  /// <summary>Google can omit unchanged scopes on refresh.</summary>
  public string[] Scopes;

  public bool HasRequiredScopes =>
    Scopes != null
    && Array.IndexOf(Scopes, YouTubeOAuthClient.UploadScope) >= 0
    && Array.IndexOf(Scopes, YouTubeOAuthClient.ChannelScope) >= 0;
}

/// <summary>Google refused a token request. <see cref="Error"/> is OAuth's code, such as invalid_grant.</summary>
internal sealed class GoogleOAuthException : Exception
{
  public string Error { get; }

  /// <summary>The link itself is gone: removed by the person, expired, or never valid.</summary>
  public bool AccessLost => Error == "invalid_grant";

  public GoogleOAuthException(string error, string description)
    : base("Google refused the request: " + error + (string.IsNullOrEmpty(description) ? "" : ". " + description))
  {
    Error = error;
  }
}

internal interface IGoogleOAuthApi
{
  Task<GoogleTokens> ExchangeCodeAsync(
    string code,
    string codeVerifier,
    string redirectUri,
    CancellationToken cancellation
  );
  Task<GoogleTokens> RefreshAsync(string refreshToken, CancellationToken cancellation);
  Task RevokeAsync(string token, CancellationToken cancellation);
}

// https://developers.google.com/identity/protocols/oauth2/native-app
internal sealed class GoogleOAuthApi : IGoogleOAuthApi
{
  private const string TokenUrl = "https://oauth2.googleapis.com/token";
  private const string RevokeUrl = "https://oauth2.googleapis.com/revoke";
  private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

  private readonly Lazy<HttpClient> _http;
  private readonly string _clientId;
  private readonly string _clientSecret;

  public GoogleOAuthApi(Lazy<HttpClient> http, string clientId, string clientSecret)
  {
    _http = http;
    _clientId = clientId;
    _clientSecret = clientSecret;
  }

  public Task<GoogleTokens> ExchangeCodeAsync(
    string code,
    string codeVerifier,
    string redirectUri,
    CancellationToken cancellation
  ) =>
    RequestTokensAsync(
      new Dictionary<string, string>
      {
        ["grant_type"] = "authorization_code",
        ["code"] = code,
        ["code_verifier"] = codeVerifier,
        ["redirect_uri"] = redirectUri,
      },
      cancellation
    );

  public Task<GoogleTokens> RefreshAsync(string refreshToken, CancellationToken cancellation) =>
    RequestTokensAsync(
      new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken },
      cancellation
    );

  public async Task RevokeAsync(string token, CancellationToken cancellation)
  {
    using CancellationTokenSource timeout = Limit(cancellation);
    using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token });
    using HttpResponseMessage response = await _http
      .Value.PostAsync(RevokeUrl, content, timeout.Token)
      .ConfigureAwait(false);
    if (response.IsSuccessStatusCode)
      return;
    GoogleOAuthException refused = await ReadRefusalAsync(response, timeout.Token).ConfigureAwait(false);
    // Already revoked, or expired: there is nothing left to remove.
    if (refused.Error != "invalid_token")
      throw refused;
  }

  private async Task<GoogleTokens> RequestTokensAsync(Dictionary<string, string> fields, CancellationToken cancellation)
  {
    using CancellationTokenSource timeout = Limit(cancellation);
    fields["client_id"] = _clientId;
    fields["client_secret"] = _clientSecret;
    DateTimeOffset asked = DateTimeOffset.UtcNow;
    using var content = new FormUrlEncodedContent(fields);
    using HttpResponseMessage response = await _http
      .Value.PostAsync(TokenUrl, content, timeout.Token)
      .ConfigureAwait(false);
    if (!response.IsSuccessStatusCode)
      throw await ReadRefusalAsync(response, timeout.Token).ConfigureAwait(false);

    JObject body = await HttpJson.ReadObjectAsync(response, timeout.Token).ConfigureAwait(false);
    string accessToken = HttpJson.Text(body, "access_token");
    int? lifetime = (int?)body?["expires_in"];
    if (string.IsNullOrEmpty(accessToken) || !(lifetime > 0))
      throw new HttpRequestException("Google answered a token request without a token.");
    return new GoogleTokens
    {
      AccessToken = accessToken,
      ExpiresAt = asked.AddSeconds(lifetime.Value),
      RefreshToken = HttpJson.Text(body, "refresh_token"),
      Scopes = HttpJson.Text(body, "scope")?.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries),
    };
  }

  // A 5xx is Google's trouble and worth trying again, so it is not reported as a refusal.
  private static async Task<GoogleOAuthException> ReadRefusalAsync(
    HttpResponseMessage response,
    CancellationToken cancellation
  )
  {
    int status = (int)response.StatusCode;
    if (status >= 500 || status == 429)
      throw new HttpRequestException("Google's sign-in service answered HTTP " + status + ".");
    JObject body = await HttpJson.ReadObjectAsync(response, cancellation).ConfigureAwait(false);
    return new GoogleOAuthException(
      HttpJson.Text(body, "error") ?? "http_" + status,
      HttpJson.Text(body, "error_description")
    );
  }

  private static CancellationTokenSource Limit(CancellationToken cancellation)
  {
    var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
    timeout.CancelAfter(Timeout);
    return timeout;
  }
}
