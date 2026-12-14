using System.Net;
using AevumLux.Core.Models;
using AevumLux.Core.Services.Implementations;
using AevumLux.Core.Services.Interfaces;

namespace AevumLux.Tests;

public class TokenActionsServiceTests
{
    private static readonly DiscoveryDocument Discovery = new()
    {
        UserinfoEndpoint = "https://idp.test/userinfo",
        IntrospectionEndpoint = "https://idp.test/introspect",
        RevocationEndpoint = "https://idp.test/revoke",
    };

    private static readonly OidcProvider Provider = new() { ClientId = "my-client" };

    private static Task<FlowStep> Run(FakeHttp http, TokenAction action, OidcProvider? provider = null, string secret = "s3cret") =>
        new TokenActionsService(http.Client).RunAsync(action, Discovery, provider ?? Provider, "the-token", secret);

    [Fact]
    public async Task UserInfo_is_a_GET_with_the_token_as_a_bearer_credential()
    {
        var http = new FakeHttp(_ => FakeHttp.Json("""{ "sub": "user-1", "name": "Test User" }"""));

        var step = await Run(http, TokenAction.UserInfo);

        var request = http.Calls.Single().Request;
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://idp.test/userinfo", request.RequestUri!.ToString());
        Assert.Equal("Bearer the-token", request.Headers.Authorization!.ToString());
        Assert.Equal(FlowStepStatus.Success, step.Status);
        Assert.Contains("user-1", step.Response!.Body);
    }

    [Fact]
    public async Task Introspection_posts_the_token_and_the_client_credentials_in_the_body()
    {
        var http = new FakeHttp(_ => FakeHttp.Json("""{ "active": true }"""));

        await Run(http, TokenAction.Introspect);

        var (request, body) = http.Calls.Single();
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://idp.test/introspect", request.RequestUri!.ToString());
        Assert.Contains("token=the-token", body);
        Assert.Contains("client_id=my-client", body);
        Assert.Contains("client_secret=s3cret", body);
    }

    [Fact]
    public async Task With_the_secret_in_a_header_it_is_sent_as_Basic_and_not_in_the_body()
    {
        var http = new FakeHttp(_ => FakeHttp.Json("""{ "active": true }"""));
        var provider = new OidcProvider { ClientId = "my-client", SecretInHeader = true };

        await Run(http, TokenAction.Introspect, provider);

        var (request, body) = http.Calls.Single();
        Assert.Equal("Basic", request.Headers.Authorization!.Scheme);
        Assert.DoesNotContain("client_secret", body);
    }

    [Theory]
    [InlineData("""{ "active": true }""", "The token is active.")]
    [InlineData("""{ "active": false }""", "not active")]
    public async Task Introspection_says_whether_the_token_is_active(string answer, string expectedText)
    {
        var step = await Run(new FakeHttp(_ => FakeHttp.Json(answer)), TokenAction.Introspect);

        Assert.Equal(FlowStepStatus.Success, step.Status);   // an inactive token is an answer, not an error
        Assert.Contains(expectedText, step.ResponseExplanation);
    }

    [Fact]
    public async Task Revocation_is_accepted_with_an_empty_answer()
    {
        var http = new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.OK));

        var step = await Run(http, TokenAction.Revoke);

        Assert.Equal("https://idp.test/revoke", http.Calls.Single().Request.RequestUri!.ToString());
        Assert.Equal(FlowStepStatus.Success, step.Status);
        Assert.Contains("Accepted", step.ResponseExplanation);
    }

    [Theory]
    [InlineData("invalid_client", "authenticate this client")]
    [InlineData("unsupported_token_type", "kind of token")]
    [InlineData("invalid_request", "could not accept the request")]
    public async Task A_refusal_is_explained_from_the_providers_own_error_code(string code, string expectedText)
    {
        var http = new FakeHttp(_ => FakeHttp.Json($$"""{ "error": "{{code}}" }""", HttpStatusCode.BadRequest));

        var step = await Run(http, TokenAction.Revoke);

        Assert.Equal(FlowStepStatus.Failed, step.Status);
        Assert.Contains(expectedText, step.ResponseExplanation);
    }

    [Fact]
    public async Task A_bearer_refusal_with_no_body_is_explained_from_the_WWW_Authenticate_header()
    {
        var http = new FakeHttp(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Unauthorized);
            response.Headers.TryAddWithoutValidation("WWW-Authenticate", "Bearer error=\"invalid_token\"");
            return response;
        });

        var step = await Run(http, TokenAction.UserInfo);

        Assert.Equal(FlowStepStatus.Failed, step.Status);
        Assert.Contains("invalid_token", step.Response!.Body);
        Assert.Contains("was not accepted", step.ResponseExplanation);
    }

    [Theory]
    [InlineData(TokenAction.Introspect, "introspection_endpoint")]
    [InlineData(TokenAction.Revoke, "revocation_endpoint")]
    [InlineData(TokenAction.UserInfo, "userinfo_endpoint")]
    public async Task A_provider_without_the_endpoint_is_told_so(TokenAction action, string endpoint)
    {
        var service = new TokenActionsService(new FakeHttp(_ => FakeHttp.Json("{}")).Client);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RunAsync(action, new DiscoveryDocument(), Provider, "the-token", ""));

        Assert.Contains(endpoint, error.Message);
    }
}
