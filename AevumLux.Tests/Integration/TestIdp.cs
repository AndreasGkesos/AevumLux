using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AevumLux.Tests.Integration;

/// <summary>
/// Starts the bundled test identity server once, on a free port, for every integration test.
/// It never uses 7087, the port the app itself uses, so the tests can run while the app is open.
/// </summary>
public class TestIdp : IAsyncLifetime
{
    private Process? _process;
    private string? _copy;

    /// <summary>A change to make to the scenario files before the server starts. The server then runs from a copy of its folder.</summary>
    protected virtual Action<string>? EditScenarios => null;

    public string BaseUrl { get; private set; } = "";

    public async Task InitializeAsync()
    {
        var dll = typeof(TestIdp).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "TestIdpDll").Value!;
        Assert.True(File.Exists(dll), $"The test server was not built: {dll}");

        if (EditScenarios is { } edit)
        {
            _copy = Path.Combine(Path.GetTempPath(), "aevumlux-test-idp-" + Guid.NewGuid().ToString("N"));
            CopyFolder(Path.GetDirectoryName(dll)!, _copy);
            edit(Path.Combine(_copy, "Scenarios"));
            dll = Path.Combine(_copy, Path.GetFileName(dll));
        }

        var port = FreePort();
        BaseUrl = $"http://localhost:{port}";

        var start = new ProcessStartInfo("dotnet", $"\"{dll}\"")
        {
            WorkingDirectory = Path.GetDirectoryName(dll)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["ASPNETCORE_URLS"] = BaseUrl;
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        _process = Process.Start(start)!;
        // Read the output so the server never blocks on a full pipe.
        _process.OutputDataReceived += (_, _) => { };
        _process.ErrorDataReceived += (_, _) => { };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        using var http = new HttpClient();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (_process.HasExited)
                throw new InvalidOperationException($"The test server exited with code {_process.ExitCode}.");
            try
            {
                if ((await http.GetAsync($"{BaseUrl}/.well-known/openid-configuration")).IsSuccessStatusCode)
                    return;
            }
            catch (HttpRequestException)
            {
                // Not listening yet.
            }
            await Task.Delay(250);
        }

        throw new TimeoutException("The test server did not answer within 30 seconds.");
    }

    public Task DisposeAsync()
    {
        if (_process is { HasExited: false })
            _process.Kill(entireProcessTree: true);
        _process?.Dispose();
        if (_copy is not null)
            Directory.Delete(_copy, recursive: true);
        return Task.CompletedTask;
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (var folder in Directory.GetDirectories(from))
            CopyFolder(folder, Path.Combine(to, Path.GetFileName(folder)));
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

[CollectionDefinition(Name)]
public sealed class TestIdpCollection : ICollectionFixture<TestIdp>
{
    public const string Name = "Test identity server";
}

/// <summary>What a client of the server does, step by step, with the redirects left for the test to read.</summary>
public sealed class IdpClient(string baseUrl) : IDisposable
{
    public const string RedirectUri = "http://localhost:7890/callback";

    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = new CookieContainer() });

    public string BaseUrl { get; } = baseUrl;

    public void Dispose() => _http.Dispose();

    /// <summary>Signs in on the device verification page, as a person on their phone. Returns the page the sign-in leads to: the "Allow" page, or the sign-in page again with its error.</summary>
    public async Task<string> SignInOnVerificationPageAsync(string userCode, string username, string password)
    {
        var login = await _http.PostAsync($"{BaseUrl}/connect/verify", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["username"] = username, ["password"] = password, ["user_code"] = userCode,
        }));
        return login.Headers.Location is null
            ? await login.Content.ReadAsStringAsync()
            : await (await _http.GetAsync(new Uri(new Uri(BaseUrl), login.Headers.Location))).Content.ReadAsStringAsync();
    }

    /// <summary>Signs in on the verification page, then presses Allow or Deny. Without the anti-forgery token the press must do nothing.</summary>
    public async Task VerifyAsync(string userCode, string username, string password, string decision, bool sendToken = true)
    {
        var page = await SignInOnVerificationPageAsync(userCode, username, password);
        var token = Regex.Match(page, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(token);

        await _http.PostAsync($"{BaseUrl}/connect/verify", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["user_code"] = userCode, ["decision"] = decision, ["__RequestVerificationToken"] = sendToken ? token : "",
        }));
    }

    public async Task<(HttpStatusCode Status, JsonElement Body)> PostFormAsync(string path, params (string Key, string Value)[] fields)
    {
        var response = await _http.PostAsync(BaseUrl + path, new FormUrlEncodedContent(fields.ToDictionary(f => f.Key, f => f.Value)));
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.StartsWith('{') ? JsonDocument.Parse(text).RootElement.Clone() : default);
    }

    public Task<(HttpStatusCode Status, JsonElement Body)> ClientCredentialsAsync(string clientId, string secret, string scope) =>
        PostFormAsync("/connect/token", ("grant_type", "client_credentials"), ("client_id", clientId), ("client_secret", secret), ("scope", scope));

    public static (string Verifier, string Challenge) NewPkce()
    {
        var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return (verifier, challenge);
    }

    /// <summary>Signs in on the login page, as the browser would, and returns where the server sent the person next.</summary>
    public async Task<(HttpStatusCode Status, Uri? Location)> AuthorizeAsync(
        string clientId, string scope, string challenge, string redirectUri = RedirectUri, bool decline = false, string responseType = "code",
        string? challengeMethod = "S256", string username = "test-user", string password = "test-password")
    {
        var query = new Dictionary<string, string>
        {
            ["client_id"] = clientId, ["response_type"] = responseType, ["scope"] = scope, ["redirect_uri"] = redirectUri,
            ["state"] = "state-1", ["nonce"] = "nonce-1",
        };
        // PKCE belongs to the code flow only; the implicit flow has no code to protect.
        // A null challengeMethod leaves PKCE out altogether.
        if (responseType == "code" && challengeMethod is not null)
        {
            query["code_challenge"] = challenge;
            query["code_challenge_method"] = challengeMethod;
        }
        // The login form posts back the whole authorize request, plus the credentials.
        var form = new Dictionary<string, string>(query) { ["username"] = username, ["password"] = password };
        if (decline)
            form["decline"] = "1";

        var url = BaseUrl + "/connect/authorize?" + string.Join("&", query.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));
        var response = await _http.PostAsync(url, new FormUrlEncodedContent(form));
        return (response.StatusCode, response.Headers.Location);
    }

    public static string? QueryValue(Uri? location, string name, bool fragment = false)
    {
        var text = fragment ? location?.Fragment.TrimStart('#') : location?.Query.TrimStart('?');
        return text?.Split('&').Select(p => p.Split('=', 2)).Where(p => p[0] == name).Select(p => Uri.UnescapeDataString(p[1])).FirstOrDefault();
    }

    /// <summary>Runs the authorization code flow up to the tokens, for a client that is allowed to.</summary>
    public async Task<(string Verifier, string Code)> GetCodeAsync(string clientId, string scope)
    {
        var (verifier, challenge) = NewPkce();
        var (_, location) = await AuthorizeAsync(clientId, scope, challenge);
        var code = QueryValue(location, "code");
        Assert.NotNull(code);
        return (verifier, code);
    }

    public Task<(HttpStatusCode Status, JsonElement Body)> ExchangeCodeAsync(string clientId, string code, string verifier, string? secret = null)
    {
        var fields = new List<(string, string)>
        {
            ("grant_type", "authorization_code"), ("client_id", clientId), ("code", code),
            ("code_verifier", verifier), ("redirect_uri", RedirectUri),
        };
        if (secret is not null)
            fields.Add(("client_secret", secret));
        return PostFormAsync("/connect/token", fields.ToArray());
    }

    public static JsonElement Claims(string jwt)
    {
        var payload = jwt.Split('.')[1].Replace('-', '+').Replace('_', '/');
        return JsonDocument.Parse(Convert.FromBase64String(payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '='))).RootElement.Clone();
    }

    public static string Error(JsonElement body) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty("error", out var e) ? e.GetString()! : "";
}

/// <summary>Holds what a test creates and disposes it all when the test ends.</summary>
public sealed class Cleanup : IDisposable
{
    private readonly List<IDisposable> _items = [];

    public T Track<T>(T item) where T : IDisposable
    {
        _items.Add(item);
        return item;
    }

    public void Dispose() => _items.ForEach(i => i.Dispose());
}
