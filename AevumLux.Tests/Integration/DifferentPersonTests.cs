using System.Net;
using System.Text.RegularExpressions;

namespace AevumLux.Tests.Integration;

/// <summary>The person a client signs in comes from that client's scenario file, not from the server.</summary>
[Collection(AnotherPersonCollection.Name)]
public class DifferentPersonTests(AnotherPersonIdp idp)
{
    private IdpClient NewClient() => new(idp.BaseUrl);

    [Fact]
    public async Task The_tokens_describe_the_person_the_scenario_file_names()
    {
        var client = NewClient();
        var pkce = IdpClient.NewPkce();

        var (_, location) = await client.AuthorizeAsync("ac-happy-path", "openid profile email api", pkce.Challenge, username: "alice", password: "alice-password");
        var (_, body) = await client.ExchangeCodeAsync("ac-happy-path", IdpClient.QueryValue(location, "code")!, pkce.Verifier);

        var claims = IdpClient.Claims(body.GetProperty("id_token").GetString()!);
        Assert.Equal("alice-001", claims.GetProperty("sub").GetString());
        Assert.Equal("Alice Example", claims.GetProperty("name").GetString());
        Assert.Equal("alice@example.test", claims.GetProperty("email").GetString());
    }

    [Fact]
    public async Task The_old_default_person_cannot_sign_in_when_the_file_names_someone_else()
    {
        var (_, challenge) = IdpClient.NewPkce();

        var (status, location) = await NewClient().AuthorizeAsync("ac-happy-path", "openid api", challenge);

        Assert.Equal(HttpStatusCode.OK, status);   // the sign-in page again
        Assert.Null(IdpClient.QueryValue(location, "code"));
    }

    [Fact]
    public async Task The_password_grant_checks_the_person_the_scenario_file_names()
    {
        var alice = await NewClient().PostFormAsync("/connect/token",
            ("grant_type", "password"), ("client_id", "ropc-happy-path"), ("client_secret", "ropc-happy-path-secret"),
            ("username", "alice"), ("password", "alice-password"), ("scope", "api"));
        var old = await NewClient().PostFormAsync("/connect/token",
            ("grant_type", "password"), ("client_id", "ropc-happy-path"), ("client_secret", "ropc-happy-path-secret"),
            ("username", "test-user"), ("password", "test-password"), ("scope", "api"));

        Assert.Equal(HttpStatusCode.OK, alice.Status);
        Assert.Equal("alice-001", IdpClient.Claims(alice.Body.GetProperty("access_token").GetString()!).GetProperty("sub").GetString());
        Assert.Equal("invalid_grant", IdpClient.Error(old.Body));
    }
}

/// <summary>A test server whose two sign-in scenarios (the code flow and the password grant) are for Alice, not for the usual person.</summary>
public sealed class AnotherPersonIdp : TestIdp
{
    protected override Action<string>? EditScenarios => folder =>
    {
        foreach (var file in new[] { "ac-happy-path.json", "ropc-happy-path.json" })
        {
            var path = Path.Combine(folder, file);
            var text = File.ReadAllText(path);
            text = text.Replace("\"test-user\"", "\"alice\"").Replace("test-password", "alice-password")
                .Replace("test-user-001", "alice-001").Replace("\"Test User\"", "\"Alice Example\"")
                .Replace("test-user@example.test", "alice@example.test");
            File.WriteAllText(path, text);
        }
    };
}

[CollectionDefinition(Name)]
public sealed class AnotherPersonCollection : ICollectionFixture<AnotherPersonIdp>
{
    public const string Name = "Test identity server with another person";
}
