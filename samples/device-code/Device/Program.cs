// A command-line tool that signs a person in through another device. Run: dotnet run
using System.Net.Http.Headers;
using System.Text.Json;

const string Provider = "http://localhost:5200";
const string ClientId = "my-device";

var http = new HttpClient();

// The endpoints come from the discovery document.
var discovery = JsonDocument.Parse(await http.GetStringAsync($"{Provider}/.well-known/openid-configuration")).RootElement;
var deviceEndpoint = discovery.GetProperty("device_authorization_endpoint").GetString()!;
var tokenEndpoint = discovery.GetProperty("token_endpoint").GetString()!;

async Task<(bool Ok, JsonElement Body)> PostAsync(string url, Dictionary<string, string> form)
{
    var response = await http.PostAsync(url, new FormUrlEncodedContent(form));
    var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    return (response.IsSuccessStatusCode, body);
}

// 1. Ask for a code.
var (started, device) = await PostAsync(deviceEndpoint, new()
{
    ["client_id"] = ClientId,
    ["scope"] = "openid profile offline_access api",
});
if (!started) throw new InvalidOperationException($"Could not start: {device}");

// 2. Tell the person where to go and what to type.
Console.WriteLine($"Open {device.GetProperty("verification_uri").GetString()}");
Console.WriteLine($"and enter the code {device.GetProperty("user_code").GetString()}");

// 3. Poll until they have done it, no faster than the server asks.
var interval = device.TryGetProperty("interval", out var seconds) ? seconds.GetInt32() : 5;
var deadline = DateTimeOffset.UtcNow.AddSeconds(device.GetProperty("expires_in").GetInt32());
JsonElement tokens = default;

while (true)
{
    await Task.Delay(TimeSpan.FromSeconds(interval));
    if (DateTimeOffset.UtcNow > deadline) throw new TimeoutException("The code expired. Run again.");

    var (ok, body) = await PostAsync(tokenEndpoint, new()
    {
        ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
        ["device_code"] = device.GetProperty("device_code").GetString()!,
        ["client_id"] = ClientId,
    });

    if (ok)
    {
        tokens = body;
        break;
    }

    switch (body.GetProperty("error").GetString())
    {
        case "authorization_pending": continue;            // not approved yet
        case "slow_down": interval += 5; continue;         // polling too fast
        default: throw new InvalidOperationException($"Sign-in failed: {body}");   // access_denied, expired_token
    }
}

// 4. Use the access token. Keep the refresh token somewhere only this user can read.
var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost:5100/orders");
request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("access_token").GetString());
var api = await http.SendAsync(request);
Console.WriteLine($"API answered {(int)api.StatusCode}: {await api.Content.ReadAsStringAsync()}");
