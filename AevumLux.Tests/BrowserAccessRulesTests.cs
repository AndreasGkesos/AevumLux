using System.Net;
using AevumLux.Core.Helpers;
using AevumLux.Core.Models;

namespace AevumLux.Tests;

public class BrowserAccessRulesTests
{
    private const string Origin = "http://localhost:7890";

    private static HttpResponseMessage Answer(HttpStatusCode status = HttpStatusCode.OK, params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(status);
        foreach (var (name, value) in headers)
            response.Headers.TryAddWithoutValidation(name, value);
        return response;
    }

    [Theory]
    [InlineData("http://localhost:7890/callback", "http://localhost:7890")]
    [InlineData("https://app.example.com/signin?x=1", "https://app.example.com")]
    [InlineData("https://app.example.com:443/signin", "https://app.example.com")]   // the usual port is left out, as in the Origin header
    [InlineData("https://app.example.com:8443/signin", "https://app.example.com:8443")]
    [InlineData("  http://localhost:7890/callback  ", "http://localhost:7890")]
    public void The_origin_is_scheme_host_and_port_of_the_redirect_URI(string redirectUri, string expected) =>
        Assert.Equal(expected, BrowserAccessRules.OriginOf(redirectUri));

    [Theory]
    [InlineData("com.example.app:/callback")]   // a mobile app's own scheme
    [InlineData("urn:ietf:wg:oauth:2.0:oob")]
    [InlineData("/callback")]
    [InlineData("")]
    [InlineData(null)]
    public void A_redirect_URI_that_is_not_a_web_address_has_no_origin(string? redirectUri) =>
        Assert.Null(BrowserAccessRules.OriginOf(redirectUri));

    // ---- the answer to the request itself

    [Fact]
    public void An_answer_naming_the_origin_passes()
    {
        var check = BrowserAccessRules.CheckAnswer("Token endpoint", Origin, Answer(headers: ("Access-Control-Allow-Origin", Origin)));
        Assert.True(check.Passed);
    }

    [Fact]
    public void A_star_passes_because_the_requests_carry_no_cookies()
    {
        var check = BrowserAccessRules.CheckAnswer("Token endpoint", Origin, Answer(headers: ("Access-Control-Allow-Origin", "*")));
        Assert.True(check.Passed);
    }

    [Fact]
    public void An_answer_without_the_header_fails_and_says_what_the_browser_does()
    {
        var check = BrowserAccessRules.CheckAnswer("Token endpoint", Origin, Answer());

        Assert.False(check.Passed);
        Assert.Contains("no Access-Control-Allow-Origin", check.Detail);
    }

    [Fact]
    public void The_headline_says_once_what_the_browser_does_when_something_fails()
    {
        var failed = new BrowserAccessResult { Origin = Origin, Checks = [new() { Name = "x", Passed = false }] };
        var passed = new BrowserAccessResult { Origin = Origin, Checks = [new() { Name = "x", Passed = true }] };

        Assert.Contains("hides the answer from your JavaScript", failed.Headline);
        Assert.DoesNotContain("hides", passed.Headline);
    }

    [Theory]
    [InlineData("http://localhost:7891")]    // another port
    [InlineData("https://localhost:7890")]   // another scheme
    [InlineData("http://localhost:7890/")]   // an origin has no path
    [InlineData("null")]
    public void An_answer_naming_another_origin_fails_and_names_both(string allowed)
    {
        var check = BrowserAccessRules.CheckAnswer("Discovery document", Origin, Answer(headers: ("Access-Control-Allow-Origin", allowed)));

        Assert.False(check.Passed);
        Assert.Contains(allowed, check.Detail);
        Assert.Contains(Origin, check.Detail);
    }

    [Fact]
    public void More_than_one_origin_fails_even_when_ours_is_among_them()
    {
        var listed = BrowserAccessRules.CheckAnswer("x", Origin, Answer(headers: ("Access-Control-Allow-Origin", $"{Origin}, http://other.test")));
        var repeated = BrowserAccessRules.CheckAnswer("x", Origin, Answer(headers: [("Access-Control-Allow-Origin", Origin), ("Access-Control-Allow-Origin", "*")]));

        Assert.False(listed.Passed);
        Assert.False(repeated.Passed);
    }

    // ---- the preflight

    private static HttpResponseMessage GoodPreflight(string methods = "GET, POST", string headers = "authorization, content-type") =>
        Answer(HttpStatusCode.NoContent, ("Access-Control-Allow-Origin", Origin), ("Access-Control-Allow-Methods", methods), ("Access-Control-Allow-Headers", headers));

    [Fact]
    public void A_preflight_that_allows_the_method_and_the_authorization_header_passes()
    {
        var check = BrowserAccessRules.CheckPreflight("UserInfo: preflight", Origin, "GET", ["authorization"], GoodPreflight());
        Assert.True(check.Passed);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.MethodNotAllowed)]
    [InlineData(HttpStatusCode.Unauthorized)]   // the sign-in check ran before CORS
    public void A_preflight_that_is_not_answered_with_a_2xx_fails_and_the_request_is_never_sent(HttpStatusCode status)
    {
        var check = BrowserAccessRules.CheckPreflight("UserInfo: preflight", Origin, "GET", ["authorization"], Answer(status, ("Access-Control-Allow-Origin", Origin)));

        Assert.False(check.Passed);
        Assert.Contains(((int)status).ToString(), check.Detail);
        Assert.Contains("never sends the request", check.Detail);
    }

    [Fact]
    public void A_preflight_without_the_origin_header_fails()
    {
        var check = BrowserAccessRules.CheckPreflight("x", Origin, "GET", ["authorization"], Answer(HttpStatusCode.NoContent, ("Access-Control-Allow-Headers", "authorization")));
        Assert.False(check.Passed);
    }

    [Fact]
    public void A_star_does_not_allow_the_authorization_header()
    {
        var check = BrowserAccessRules.CheckPreflight("x", Origin, "GET", ["authorization"], GoodPreflight(headers: "*"));

        Assert.False(check.Passed);
        Assert.Contains("A * does not cover it", check.Detail);
    }

    [Fact]
    public void A_star_allows_any_other_header()
    {
        var check = BrowserAccessRules.CheckPreflight("x", Origin, "POST", ["x-requested-with"], GoodPreflight(headers: "*"));
        Assert.True(check.Passed);
    }

    [Fact]
    public void Header_names_are_compared_without_regard_to_case()
    {
        var check = BrowserAccessRules.CheckPreflight("x", Origin, "GET", ["authorization"], GoodPreflight(headers: "Authorization,Content-Type"));
        Assert.True(check.Passed);
    }

    [Fact]
    public void A_method_other_than_GET_HEAD_or_POST_has_to_be_listed()
    {
        var missing = BrowserAccessRules.CheckPreflight("x", Origin, "PUT", [], GoodPreflight(methods: "GET, POST"));
        var listed = BrowserAccessRules.CheckPreflight("x", Origin, "PUT", [], GoodPreflight(methods: "GET, PUT"));

        Assert.False(missing.Passed);
        Assert.Contains("PUT", missing.Detail);
        Assert.True(listed.Passed);
    }

    [Fact]
    public void GET_and_POST_need_no_Allow_Methods_header()
    {
        var response = Answer(HttpStatusCode.NoContent, ("Access-Control-Allow-Origin", Origin), ("Access-Control-Allow-Headers", "authorization"));
        Assert.True(BrowserAccessRules.CheckPreflight("x", Origin, "GET", ["authorization"], response).Passed);
    }
}
