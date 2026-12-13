using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

/// <summary>
/// Gives every request an access token, and fetches one only when it needs to. A program that asks for
/// a token on every call wastes time and may be throttled by its identity server. The token is kept
/// until a minute before it expires, then replaced. Put it in front of the HttpClient that talks to your
/// API and the rest of your code never thinks about tokens.
/// </summary>
public sealed class AccessTokenHandler(HttpClient identityServer, string clientId, string clientSecret, string scope) : DelegatingHandler
{
    private record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);

    private readonly SemaphoreSlim _lock = new(1, 1);   // two calls at once must not both fetch
    private string? _token;
    private DateTimeOffset _renewAt;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await GetTokenAsync(cancellationToken));
        return await base.SendAsync(request, cancellationToken);
    }

    private async Task<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_token is null || DateTimeOffset.UtcNow >= _renewAt)
            {
                var response = await identityServer.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials",
                    ["client_id"] = clientId,
                    ["client_secret"] = clientSecret,
                    ["scope"] = scope,
                }), cancellationToken);
                response.EnsureSuccessStatusCode();

                var token = (await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken))!;
                _token = token.AccessToken;
                _renewAt = DateTimeOffset.UtcNow.AddSeconds(token.ExpiresIn - 60);
            }

            return _token;
        }
        finally
        {
            _lock.Release();
        }
    }
}
