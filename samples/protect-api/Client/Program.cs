// Two programs call the orders API, each as itself: no person, only a client id, a secret and the scopes it was given.
// Start the identity server and the API first, then: dotnet run
using System.Net.Http.Json;

// One HttpClient per identity. The handler adds the token; the code below never mentions one.
static HttpClient ApiClientFor(string clientId, string scope) => new(new AccessTokenHandler(
    new HttpClient { BaseAddress = new Uri("http://localhost:5200") }, clientId, clientId + "-secret", scope)
{
    InnerHandler = new HttpClientHandler(),
})
{
    BaseAddress = new Uri("http://localhost:5100"),
    Timeout = TimeSpan.FromSeconds(10),   // the default is 100 seconds
};

static async Task Show(string who, HttpClient client, HttpMethod method, string path, object? body = null)
{
    using var request = new HttpRequestMessage(method, path);
    if (body is not null)
        request.Content = JsonContent.Create(body);

    using var response = await client.SendAsync(request);
    var text = await response.Content.ReadAsStringAsync();

    // 401: the API doesn't accept the token (missing, expired, wrong audience). 403: it does, but the
    // token may not do this. Different problems, fixed in different places.
    Console.WriteLine($"{who,-14} {method,-6} {path,-18} -> {(int)response.StatusCode} {response.StatusCode}  {(text.Length > 90 ? text[..90] + "…" : text)}");
}

var reader = ApiClientFor("reporting-job", "orders.read");
var writer = ApiClientFor("my-service", "orders.read orders.write");
var billing = ApiClientFor("my-service", "billing.read");   // a genuine token, but made for another API

await Show("reporting-job", reader, HttpMethod.Get, "/api/orders");
await Show("reporting-job", reader, HttpMethod.Post, "/api/orders", new { item = "Cable", quantity = 3 });   // 403: no orders.write
await Show("my-service", writer, HttpMethod.Post, "/api/orders", new { item = "Cable", quantity = 3 });
await Show("my-service", writer, HttpMethod.Post, "/api/orders", new { item = "", quantity = 0 });           // 400: breaks the rules
await Show("my-service", writer, HttpMethod.Get, "/api/orders");
await Show("my-service", writer, HttpMethod.Delete, "/api/orders/3");                                        // 403: no admin role
await Show("my-service", writer, HttpMethod.Get, "/api/orders/all");                                         // 403: no admin role
await Show("billing token", billing, HttpMethod.Get, "/api/orders");                                         // 401: aud is billing-api, not orders-api
await Show("no token", new HttpClient { BaseAddress = new Uri("http://localhost:5100") }, HttpMethod.Get, "/api/orders");   // 401
await Show("no token", new HttpClient { BaseAddress = new Uri("http://localhost:5100") }, HttpMethod.Get, "/api/health");   // 200: public
