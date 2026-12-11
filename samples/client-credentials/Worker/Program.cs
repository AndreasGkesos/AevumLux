// A background service that calls an API as itself. Run: dotnet run
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

const string TokenEndpoint = "http://localhost:5200/connect/token";   // from the discovery document
const string ClientId = "my-worker";
// A secret belongs in an environment variable or a secret store, never in source control.
var clientSecret = Environment.GetEnvironmentVariable("WORKER_SECRET") ?? "my-worker-secret";

var http = new HttpClient();
Token? token = null;
var expiresAt = DateTimeOffset.MinValue;

// Reuse the token until shortly before it expires. Don't ask for a new one on every call.
async Task<string> GetTokenAsync()
{
    if (token is not null && DateTimeOffset.UtcNow < expiresAt - TimeSpan.FromSeconds(60))
        return token.AccessToken;

    var response = await http.PostAsync(TokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
    {
        ["grant_type"] = "client_credentials",
        ["client_id"] = ClientId,
        ["client_secret"] = clientSecret,
        ["scope"] = "api",
    }));

    if (!response.IsSuccessStatusCode)
        throw new InvalidOperationException($"Token request failed: {await response.Content.ReadAsStringAsync()}");

    token = (await response.Content.ReadFromJsonAsync<Token>())!;
    expiresAt = DateTimeOffset.UtcNow.AddSeconds(token.ExpiresIn);
    Console.WriteLine($"Got a new token, valid for {token.ExpiresIn} seconds");
    return token.AccessToken;
}

async Task<HttpResponseMessage> CallApiAsync()
{
    var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost:5100/orders");
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await GetTokenAsync());
    return await http.SendAsync(request);
}

for (var run = 1; run <= 3; run++)
{
    var response = await CallApiAsync();

    // The API may refuse a token early, for example after the provider changed its keys: try once more.
    if (response.StatusCode == HttpStatusCode.Unauthorized)
    {
        token = null;
        response = await CallApiAsync();
    }

    Console.WriteLine($"Run {run}: API answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    await Task.Delay(TimeSpan.FromSeconds(1));
}

// There is no refresh token: when this one expires, the service asks again with its secret.
record Token(
    [property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("expires_in")] int ExpiresIn);
