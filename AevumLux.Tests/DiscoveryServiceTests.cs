using System.Net;
using AevumLux.Core.Models;
using AevumLux.Core.Services.Implementations;
using Microsoft.Extensions.Logging.Abstractions;

namespace AevumLux.Tests;

public class DiscoveryServiceTests
{
    private const string Document = """
        { "issuer": "https://idp.test", "authorization_endpoint": "https://idp.test/authorize",
          "token_endpoint": "https://idp.test/token", "jwks_uri": "https://idp.test/jwks",
          "code_challenge_methods_supported": ["S256"] }
        """;

    private static DiscoveryService Service(FakeHttp http) => new(http.Client, NullLogger<DiscoveryService>.Instance);

    [Fact]
    public async Task The_document_is_read_with_its_endpoints_and_the_raw_text()
    {
        var http = new FakeHttp(_ => FakeHttp.Json(Document));

        var document = await Service(http).FetchDiscoveryDocumentAsync("https://idp.test");

        Assert.Equal("https://idp.test/token", document.TokenEndpoint);
        Assert.Equal(["S256"], document.CodeChallengeMethodsSupported);
        Assert.Equal(Document, document.RawJson);
        Assert.Equal("https://idp.test/.well-known/openid-configuration", http.Calls.Single().Request.RequestUri!.ToString());
    }

    [Theory]
    [InlineData("https://idp.test/")]                                                  // a trailing slash
    [InlineData("https://idp.test/.well-known/openid-configuration")]                  // the whole address pasted
    [InlineData("  https://idp.test  ")]                                              // spaces around it
    public async Task The_address_is_the_same_however_the_issuer_is_typed(string typed)
    {
        var http = new FakeHttp(_ => FakeHttp.Json(Document));

        await Service(http).FetchDiscoveryDocumentAsync(typed);

        Assert.Equal("https://idp.test/.well-known/openid-configuration", http.Calls.Single().Request.RequestUri!.ToString());
    }

    [Fact]
    public async Task An_issuer_with_a_path_keeps_it()
    {
        var http = new FakeHttp(_ => FakeHttp.Json(Document));

        await Service(http).FetchDiscoveryDocumentAsync("https://idp.test/realms/main");

        Assert.Equal("https://idp.test/realms/main/.well-known/openid-configuration", http.Calls.Single().Request.RequestUri!.ToString());
    }

    [Theory]
    [InlineData("idp.test")]
    [InlineData("ftp://idp.test")]
    public async Task An_issuer_that_is_not_a_web_address_is_explained(string issuer)
    {
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => Service(new FakeHttp(_ => FakeHttp.Json(Document))).FetchDiscoveryDocumentAsync(issuer));

        Assert.Contains("not a full address", error.Message);
    }

    [Fact]
    public async Task A_server_that_publishes_only_RFC_8414_metadata_is_found_at_its_own_address()
    {
        var http = new FakeHttp(request => request.RequestUri!.AbsolutePath.StartsWith("/.well-known/oauth-authorization-server")
            ? FakeHttp.Json(Document)
            : new HttpResponseMessage(HttpStatusCode.NotFound));

        var document = await Service(http).FetchDiscoveryDocumentAsync("https://idp.test/tenant");

        Assert.Equal("https://idp.test/token", document.TokenEndpoint);
        Assert.Equal("/.well-known/oauth-authorization-server/tenant", http.Calls.Last().Request.RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task When_neither_address_has_a_document_the_error_names_the_first_one_and_gives_examples()
    {
        var http = new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => Service(http).FetchDiscoveryDocumentAsync("https://idp.test"));

        Assert.Contains("No discovery document at https://idp.test/.well-known/openid-configuration", error.Message);
        Assert.Contains("Keycloak", error.Message);
        Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
    }

    [Fact]
    public async Task An_answer_that_is_not_a_document_is_refused()
    {
        var http = new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>Welcome</html>") });

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => Service(http).FetchDiscoveryDocumentAsync("https://idp.test"));

        Assert.Contains("isn't a discovery document", error.Message);
    }

    // ---- The issuer in the document against the one that was asked for (OpenID Connect Discovery 4.3)

    private static DiscoveryDocument NamingIssuer(string issuer) => new() { Issuer = issuer };

    [Theory]
    [InlineData("https://idp.test", "https://idp.test")]
    [InlineData("https://idp.test/", "https://idp.test")]                                         // a trailing slash is ignored
    [InlineData("https://idp.test", "https://idp.test/.well-known/openid-configuration")]         // so is a pasted well-known path
    [InlineData("https://IDP.test", "https://idp.test")]                                          // and the case of the host
    public void The_same_issuer_gives_no_warning(string inDocument, string requested) =>
        Assert.Null(NamingIssuer(inDocument).IssuerMismatch(requested));

    [Fact]
    public void A_different_issuer_is_warned_about_and_both_are_named()
    {
        var warning = NamingIssuer("https://evil.test").IssuerMismatch("https://idp.test");

        Assert.Contains("https://evil.test", warning);
        Assert.Contains("https://idp.test", warning);
    }

    [Fact]
    public void Microsofts_shared_endpoint_template_accepts_any_tenant()
    {
        var shared = NamingIssuer("https://login.microsoftonline.com/{tenantid}/v2.0");

        Assert.Null(shared.IssuerMismatch("https://login.microsoftonline.com/0b3a1f7e-1111-2222-3333-444444444444/v2.0"));
        Assert.NotNull(shared.IssuerMismatch("https://elsewhere.test/0b3a1f7e/v2.0"));
    }
}
