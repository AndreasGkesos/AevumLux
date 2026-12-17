using System.IdentityModel.Tokens.Jwt;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Web;
using AevumLux.Core.Helpers;
using AevumLux.Core.Models;
using AevumLux.Core.Services.Interfaces;

namespace AevumLux.Core.Services.Implementations;

/// <summary>
/// Executes OIDC/OAuth 2.0 flows against a real token endpoint, yielding each step as it
/// completes so the UI can render a live timeline instead of a single request/response pair.
/// </summary>
public sealed class FlowSimulatorService : IFlowSimulatorService
{
    private readonly HttpClient _httpClient;
    private readonly IAuthorizationRedirectHandler _redirectHandler;
    private readonly ITokenValidationService _tokenValidationService;
    private readonly BrowserAccessProbe _browserProbe;

    /// <summary>
    /// Static explanation text for every OAuth 2.0 / OIDC parameter Flow Simulator can show,
    /// keyed by parameter name — one shared source so the same param means the same thing no
    /// matter which flow or scenario surfaces it. The actual value seen in a given run is never
    /// stored here; see <see cref="Explain"/>, which pairs a key's explanation with a per-call
    /// value to build the <see cref="ParameterExplanation"/> shown in the UI.
    /// </summary>
    private static readonly Dictionary<string, string> ParameterExplanations = new()
    {
        ["response_type_code"] = "Tells the server AevumLux wants an authorization code back, not a token directly (that's the Implicit flow). Fixed value for this flow, always \"code\".",
        ["response_type_token"] = "Tells the server to put the access token directly in the redirect's URL fragment, instead of a code to exchange. This is the property that makes Implicit deprecated — see the warning below.",
        ["client_id"] = "Identifies which registered application is making this request. Comes from the Client ID field above (or the selected scenario provider).",
        ["redirect_uri"] = "Where the server should send the browser back to after the user signs in. Must exactly match what's registered on the server, or the request is rejected before any login page is shown.",
        ["scope"] = "Space-delimited list of permissions being requested. \"offline_access\" asks for a refresh token. The server decides whether to give one, and some also require prompt=consent. Google is different: it rejects offline_access and wants access_type=offline instead, sent from the Extra parameters tab.",
        ["scope_refresh"] = "Optional on a refresh: ask for fewer scopes than the sign-in granted, never more. Without it you get the same scopes again.",
        ["scope_granted"] = "The scopes actually granted — may be narrower than what was requested if the server or user restricted it.",
        ["nonce"] = "A random value for this login. The server copies it into the ID token, and AevumLux checks it matches, so an ID token from another login can't be replayed here. Only sent when the scope includes openid.",
        ["claim_azp"] = "Authorized party: the application the ID token was issued to. If present, it must be your client_id.",
        ["claim_iss"] = "Who issued the ID token. Must match the issuer in the discovery document exactly. The exception is Microsoft Entra's shared (common) endpoint, whose issuer contains {tenantid}: put the token's tid there before comparing, and accept only the tenants you allow.",
        ["claim_aud"] = "Who the ID token is for. Must be this app's client_id. An access token's audience is the API instead.",
        ["claim_sub"] = "The identity provider's identifier for the user. Use iss + sub to recognise a returning user, not the name or email.",
        ["claim_exp"] = "When the ID token expires, in seconds since 1970.",
        ["claim_nonce"] = "Must equal the nonce AevumLux sent on the authorize request.",
        ["claim_at_hash"] = "A hash of the access token issued alongside, so the two can't be swapped.",
        ["state"] = "A random value AevumLux generated just for this request. The server is expected to echo it back unchanged; if it doesn't match, that's a sign of a forged/replayed redirect (CSRF), so AevumLux rejects the response.",
        ["state_echoed"] = "Echoed back exactly as AevumLux sent it — checked against the original value to rule out a forged/replayed redirect.",
        ["code_challenge"] = "SHA-256 hash of a secret (code_verifier) AevumLux generated and is keeping to itself. Sent now so the server can later verify the token exchange is coming from this same client.",
        ["code_challenge_method"] = "Tells the server which hashing method was used for code_challenge. Always S256 here (the secure option — the weaker \"plain\" method sends the verifier unhashed and should never be used).",
        ["grant_type_authorization_code"] = "Tells the token endpoint which OAuth flow this request is completing — matching the code/PKCE handshake from the earlier steps.",
        ["grant_type_client_credentials"] = "Tells the token endpoint AevumLux is authenticating as itself — no user, no browser, no authorization code involved.",
        ["grant_type_refresh_token"] = "Tells the token endpoint AevumLux is exchanging a refresh token for a new access token, not starting a fresh sign-in.",
        ["grant_type_device_code"] = "Tells the token endpoint this is a device-flow poll, not a normal token exchange.",
        ["grant_type_password"] = "Tells the token endpoint this request carries raw resource-owner credentials directly — the defining, deprecated characteristic of this flow.",
        ["code"] = "The one-time authorization code the server issued after the user signed in. Single-use and short-lived — exchanging it a second time will fail.",
        ["code_verifier"] = "The original secret AevumLux generated when the flow started, now revealed for the first time. The server hashes it and checks the result matches the code_challenge sent earlier — proving this exchange request is coming from the same client/session that started the flow, not an attacker who only intercepted the code.",
        ["authorization_header"] = "Basic plus base64 of client_id:client_secret. The secret goes here instead of in the body; base64 is encoding, not encryption, so it is only safe over HTTPS.",
        ["client_secret"] = "A shared secret only the client and the server know, proving this request really is coming from the application registered with that client_id. Anyone with the secret can authenticate as that client, so it must never be exposed to end users or shipped in client-side code.",
        ["refresh_token"] = "The long-lived credential from a previous Authorization Code run. Typically opaque or encrypted (unlike an access token, it's not meant to be inspected) — pasted in above.",
        ["device_code"] = "A long, unguessable code AevumLux keeps to itself and uses to poll the token endpoint — never shown to the person.",
        ["user_code"] = "A short, human-typeable code shown to the person, who enters it at the verification URL on a separate device to approve this pending request.",
        ["verification_uri"] = "Where the person goes to sign in and enter the user_code — typically visited on a phone or another computer, not the device that's polling.",
        ["expires_in_device"] = "Seconds until this device_code/user_code pair expires unapproved — after this, AevumLux has to request a new pair and show a new code.",
        ["username"] = "Typed into the identity provider's own login page, not an AevumLux field. This simulator's popup is an embedded browser though, so AevumLux can read the value, and shows it in the request below. A real app should open the system browser, where it can't.",
        ["password"] = "Typed into the identity provider's own login page. Masked in this list, but this simulator's embedded popup can read it, and the raw request body shows it in clear text. A real app using the system browser never sees it.",
        ["error"] = "The standard OAuth error code the server sent back instead of a code. The same words appear in every provider, so a client can act on them.",
        ["error_description"] = "A sentence for the developer, in the provider's own words. Not for showing to the person, and its wording differs between providers.",
        ["decline"] = "Sent by the button the person pressed, not carried over from the authorize request. A provider with a Cancel or Deny button answers it by sending the browser back to your redirect_uri with error=access_denied.",
        ["carried_forward"] = "Carried forward from the original authorize request so the server can resume it once sign-in succeeds.",
        ["username_ropc"] = "The user's real username, typed into AevumLux's own UI and sent straight to the token endpoint — never to the identity provider's own login page. This is the anti-pattern this flow demonstrates.",
        ["password_ropc"] = "The user's real password, collected by AevumLux (masked here, but sent in the clear in the actual request body below). Compare to Authorization Code, where an app using the system browser never sees this value at all.",
        ["access_token"] = "The credential an app uses to call an API, sent as \"Authorization: Bearer <token>\". It stands for the user, or for the application itself in Client Credentials. This simulator does not call an API with it.",
        ["access_token_fragment"] = "The access token itself, sitting right here in the URL fragment — visible in browser history, dev tools, and anywhere else this URL ends up. This is the anti-pattern: compare to Authorization Code, where the token only ever travels in a POST body.",
        ["id_token"] = "An OpenID Connect token describing who the user is (a JWT AevumLux can decode directly) — distinct from the access token, which is what the API checks.",
        ["token_type"] = "How the access token should be presented — \"Bearer\" means any holder of the token can use it, so it must be kept as confidential as a password.",
        ["expires_in"] = "Seconds until the access token expires. After this, API calls with it will be rejected and AevumLux needs a new one (via refresh_token, or by repeating this flow).",
    };

    /// <summary>
    /// Builds a <see cref="ParameterExplanation"/> for the Breakdown table by pairing a
    /// parameter's static, shared explanation (looked up by <paramref name="key"/> in
    /// <see cref="ParameterExplanations"/>) with the actual value seen in this specific run.
    /// <paramref name="key"/> is usually the parameter's own name, but a handful of parameters
    /// carry a different explanation depending on context (e.g. response_type's value differs
    /// per flow) — for those, <paramref name="key"/> is a distinct lookup key while
    /// <paramref name="displayName"/> is what's actually shown as the parameter's name.
    /// </summary>
    private const string UnreportedStatusNote = "The popup does not report status codes, so this is the standard one for this step, not one read from the server.";

    private static ParameterExplanation Explain(string key, string value, string? displayName = null) =>
        new() { Name = displayName ?? key, Value = value, Explanation = ParameterExplanations.GetValueOrDefault(key, string.Empty) };

    public FlowSimulatorService(HttpClient httpClient, IAuthorizationRedirectHandler redirectHandler, ITokenValidationService tokenValidationService)
    {
        _tokenValidationService = Guard.AgainstNull(tokenValidationService, nameof(tokenValidationService));
        _httpClient = Guard.AgainstNull(httpClient, nameof(httpClient));
        _redirectHandler = Guard.AgainstNull(redirectHandler, nameof(redirectHandler));
        _browserProbe = new BrowserAccessProbe(httpClient);
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<FlowStep> SimulateAuthorizationCodePkceAsync(
        OidcProvider provider,
        DiscoveryDocument discovery,
        string rawClientSecret,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Guard.AgainstNull(provider, nameof(provider));
        Guard.AgainstNull(discovery, nameof(discovery));

        if (string.IsNullOrWhiteSpace(discovery.AuthorizationEndpoint))
            throw new InvalidOperationException("The discovery document has no authorization_endpoint.");
        if (string.IsNullOrWhiteSpace(discovery.TokenEndpoint))
            throw new InvalidOperationException("The discovery document has no token_endpoint.");

        var (codeVerifier, codeChallenge) = GeneratePkcePair();
        var state = GenerateRandomUrlSafeString(16);
        // Asking for openid is what turns an OAuth login into an OpenID Connect one.
        var wantsIdToken = provider.Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("openid");
        var nonce = wantsIdToken ? GenerateRandomUrlSafeString(16) : null;
        var step = 0;

        // Step 1: client sends the authorize request.
        var authorizeRequestStep = new FlowStep
        {
            StepNumber = ++step,
            Title = "Client calls the authorize endpoint",
            InYourApp = "Your step 1. Start the login.\nBefore you start: register the app at your provider as a SPA, web or native app. (At Microsoft Entra a browser app needs the SPA platform. To try the flow in AevumLux, register the redirect URI as desktop or web instead, because Entra redeems SPA codes only from a browser.)\nYou need: authorization_endpoint (from discovery), client_id, a redirect_uri registered at your provider, and scope: openid to learn who signed in, your API's scope (Auth0 also needs an audience parameter) and offline_access for a refresh token (some providers also need prompt=consent; Google instead wants the parameter access_type=offline and no offline_access scope).\nDo: create a random code_verifier (43 to 128 characters), state and, for openid, nonce. Save them. Send the whole browser to the endpoint with client_id, redirect_uri, scope, state, nonce (for openid), response_type=code, code_challenge=BASE64URL(SHA256(code_verifier)) without padding, and code_challenge_method=S256. A maintained library does all of this.\n• SPA: save in sessionStorage, then window.location.assign(url). Library: oidc-client-ts.\n• Server web app: save in the session or an encrypted cookie, then redirect. ASP.NET: AddCookie plus AddOpenIdConnect with ResponseType = \"code\", and SaveTokens = true if you call APIs. Register https://your-app/signin-oidc, its default redirect path.\n• Desktop or mobile: open the system browser, never an embedded one. Libraries: AppAuth, MSAL, Duende OidcClient.",
            Explanation = "AevumLux builds the authorization URL and opens it in a browser popup. A PKCE code_challenge is sent now; only AevumLux holds the matching code_verifier, so a stolen authorization code alone can't be exchanged for a token.",
            Status = FlowStepStatus.InProgress,
            StartedAt = DateTime.UtcNow,
        };
        yield return authorizeRequestStep;

        var signInExtras = ExtraParameters.Parse(provider.SignInParameters);
        var authorizeUrl = AddToQuery(BuildAuthorizeUrl(discovery.AuthorizationEndpoint!, provider, state, codeChallenge, nonce), signInExtras);
        authorizeRequestStep.Request = new HttpRequestDetail
        {
            Method = "GET",
            Url = authorizeUrl.AbsoluteUri,
            Parameters =
            [
                Explain("response_type_code", "code", "response_type"),
                Explain("client_id", provider.ClientId),
                Explain("redirect_uri", provider.RedirectUri),
                Explain("scope", provider.Scopes),
                Explain("state", state),
                Explain("code_challenge", codeChallenge),
                Explain("code_challenge_method", "S256"),
                .. nonce is null ? Array.Empty<ParameterExplanation>() : [Explain("nonce", nonce)],
                .. signInExtras.Select(ExplainExtra),
            ],
        };

        // Channel bridges the popup's synchronous login-submission callback (fired from a
        // WebView2 event handler) into this async iterator. Started here, before step 1 is
        // finalized, so an outright rejection of this very GET (e.g. redirect_uri mismatch) —
        // which the server can return before any login page ever shows — is caught as step 1's
        // own failure instead of silently leaving the flow stuck on a later step that assumes a
        // login page was shown.
        var loginSubmissionChannel = Channel.CreateBounded<HttpRequestDetail>(1);

        var pageShown = new TaskCompletionSource();
        var pageFailed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var authorizeStatus = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        var redirectTask = _redirectHandler.CaptureRedirectAsync(
            authorizeUrl,
            provider.RedirectUri,
            onLoginSubmitted: request => loginSubmissionChannel.Writer.TryWrite(request),
            onPageShown: () => pageShown.TrySetResult(),
            onAuthorizeResponse: status => authorizeStatus.TrySetResult(status),
            onPageFailed: reason => pageFailed.TrySetResult(reason),
            cancellationToken);

        // Give the popup a moment to actually navigate and get a response back — an outright
        // rejection of this GET (e.g. redirect_uri mismatch) surfaces as an
        // AuthorizeRequestRejectedException on redirectTask well before any login page would
        // ever show. Racing against a short delay here is what lets step 1 catch that failure
        // itself, instead of only finding out much later when a step that assumes success is
        // already underway.
        var rejection = await WaitForRejectionAsync(redirectTask, authorizeStatus.Task, pageShown.Task, pageFailed.Task, cancellationToken);
        if (rejection is not null)
        {
            authorizeRequestStep.Status = FlowStepStatus.Failed;
            authorizeRequestStep.CompletedAt = DateTime.UtcNow;
            // The Response half of the card is what the UI's Failed badge/error text are gated
            // on (Visibility bound to Response != null) — without this, a failure with no
            // Response set renders as an entirely blank right-hand card, invisible with no
            // indication anything happened at all.
            authorizeRequestStep.Response = new HttpResponseDetail
            {
                StatusCode = rejection.StatusCode,
                Body = rejection.ResponseBody,
            };
            authorizeRequestStep.Error = new FlowError
            {
                ErrorCode = "authorize_request_rejected",
                RawResponse = rejection.ResponseBody,
                PlainEnglishExplanation = $"The server rejected the authorize request outright (HTTP {rejection.StatusCode}), before showing any login page. Your app would get no redirect back." + (rejection.ResponseBody.Length > 0 ? " The provider's reason is in the response below." : string.Empty),
                LikelyCauses = ["The redirect URI isn't registered for this client, or differs by a character (scheme, port, path or trailing slash)", "The client ID is wrong, or belongs to another tenant or environment", "The client isn't allowed this flow or one of the scopes"],
                ActionableFix = "Read the provider's reason in the response, then compare the client ID, redirect URI and scope with the app registration at your provider.",
            };
            yield return authorizeRequestStep;
            yield break;
        }

        authorizeRequestStep.Status = FlowStepStatus.Success;
        authorizeRequestStep.CompletedAt = DateTime.UtcNow;
        yield return authorizeRequestStep;

        // Step 2: the IdP responds with the login page.
        var loginPageStep = new FlowStep
        {
            StepNumber = ++step,
            Title = "Identity provider responds with the login page",
            InYourApp = "Nothing to build: the login page belongs to the identity provider. Don't copy it or put it in an iframe. With an existing session no page appears and the browser comes straight back.",
            Status = FlowStepStatus.InProgress,
            StartedAt = DateTime.UtcNow,
        };
        yield return loginPageStep;

        await Task.WhenAny(pageShown.Task, pageFailed.Task, redirectTask);
        CompleteLoginPageStep(loginPageStep, pageShown.Task.IsCompleted, pageFailed.Task.IsCompleted ? pageFailed.Task.Result : null, redirectTask.Exception?.InnerException);
        yield return loginPageStep;

        // Step 3: the user types credentials; the client's popup submits them.
        var credentialSubmitStep = new FlowStep
        {
            StepNumber = ++step,
            Title = "User types credentials, client submits them",
            InYourApp = "Nothing to write. Your app never handles the username or password in this flow. If you're adding a password field for it, you're building the password flow instead.",
            Explanation = "The person signing in types a username and password into the identity provider's login page (shown in the popup) and submits the form. The form sends a POST to the provider. Because the popup is an embedded browser, AevumLux can read what is submitted and shows it here so you can see the request. That is also why real native apps should use the system browser instead (RFC 8252).",
            Status = FlowStepStatus.InProgress,
            StartedAt = DateTime.UtcNow,
        };
        yield return credentialSubmitStep;

        var loginSubmittedTask = loginSubmissionChannel.Reader.ReadAsync(cancellationToken).AsTask();

        var firstCompleted = await Task.WhenAny(redirectTask, loginSubmittedTask);
        if (firstCompleted == loginSubmittedTask && loginSubmittedTask.IsCompletedSuccessfully)
        {
            credentialSubmitStep.Request = loginSubmittedTask.Result;
            AnnotateLoginSubmissionParameters(credentialSubmitStep.Request);
        }

        Uri? redirectResult = null;
        Exception? redirectException = null;
        try
        {
            redirectResult = await redirectTask;
        }
        catch (Exception ex)
        {
            redirectException = ex;
        }

        if (credentialSubmitStep.Request is null && loginSubmittedTask.IsCompletedSuccessfully)
        {
            credentialSubmitStep.Request = loginSubmittedTask.Result;
            AnnotateLoginSubmissionParameters(credentialSubmitStep.Request);
        }

        if (redirectException is not null || redirectResult is null)
        {
            if (pageShown.Task.IsCompleted && credentialSubmitStep.Request is null)
            {
                MarkPageAsNotSignIn(loginPageStep);
                yield return loginPageStep;
            }

            credentialSubmitStep.Status = FlowStepStatus.Failed;
            credentialSubmitStep.CompletedAt = DateTime.UtcNow;
            credentialSubmitStep.Error = RedirectCaptureError(redirectException);
            yield return credentialSubmitStep;
            yield break;
        }

        CompleteCredentialStep(credentialSubmitStep, pageShown.Task.IsCompleted);
        yield return credentialSubmitStep;

        if (pageShown.Task.IsCompleted && credentialSubmitStep.Request is not null)
        {
            loginPageStep.ResponseExplanation += " It was a sign-in page: the form was submitted and the provider sent the browser back.";
            yield return loginPageStep;
        }

        // Step 4: the IdP validates the credentials and responds with a redirect containing the code.
        var queryParams = HttpUtility.ParseQueryString(redirectResult.Query);
        var returnedState = queryParams["state"];
        var error = queryParams["error"];
        var code = queryParams["code"];

        var authRedirectStep = new FlowStep
        {
            StepNumber = ++step,
            Title = "Identity provider validates and redirects back with a code",
            InYourApp = "Expect two kinds of redirect to your redirect_uri: one with code and state, and one with error (for example access_denied when the user cancels). Handle both.",
            Explanation = "The server checks the submitted credentials. If they're valid, instead of returning a page it returns an HTTP redirect (302) pointing at the client's redirect_uri, with an authorization code attached to the URL as a query parameter.",
            Status = FlowStepStatus.InProgress,
            StartedAt = DateTime.UtcNow,
            ResponseExplanation = UnreportedStatusNote,
            Response = new HttpResponseDetail
            {
                StatusCode = 302,
                ReasonPhrase = "Found",
                Body = redirectResult.ToString(),
                Parameters =
                [
                    // No code when the server answered with an error instead.
                    .. string.IsNullOrEmpty(code) ? Array.Empty<ParameterExplanation>() : [Explain("code", code)],
                    .. error is null ? Array.Empty<ParameterExplanation>() : [Explain("error", error)],
                    .. queryParams["error_description"] is { Length: > 0 } description ? [Explain("error_description", description)] : Array.Empty<ParameterExplanation>(),
                    Explain("state_echoed", returnedState ?? string.Empty, "state"),
                ],
            },
        };
        yield return authRedirectStep;

        if (returnedState != state)
        {
            authRedirectStep.Status = FlowStepStatus.Failed;
            authRedirectStep.CompletedAt = DateTime.UtcNow;
            authRedirectStep.Error = new FlowError
            {
                ErrorCode = "state_mismatch",
                RawResponse = redirectResult.Query,
                PlainEnglishExplanation = "The 'state' value returned by the server doesn't match the one AevumLux sent — a sign the redirect may not be trustworthy (e.g. a cross-site request forgery attempt).",
                LikelyCauses = ["The redirect belongs to an earlier or different login", "The provider doesn't return state unchanged"],
                ActionableFix = "Don't use the code or token. Run the flow again.",
            };
            yield return authRedirectStep;
            yield break;
        }

        // RFC 9207: a provider that names itself on the redirect must be the one we sent the user to.
        var returnedIssuer = queryParams["iss"];
        if (returnedIssuer is not null && discovery.Issuer is not null && returnedIssuer != discovery.Issuer)
        {
            authRedirectStep.Status = FlowStepStatus.Failed;
            authRedirectStep.CompletedAt = DateTime.UtcNow;
            authRedirectStep.Error = new FlowError
            {
                ErrorCode = "issuer_mismatch",
                RawResponse = redirectResult.Query,
                PlainEnglishExplanation = $"The redirect came from '{returnedIssuer}', but this login was sent to '{discovery.Issuer}'.",
                LikelyCauses = ["A response from a different provider (a mix-up attack)", "A provider that reports its issuer inconsistently"],
                ActionableFix = "Do not exchange the code or use the token.",
            };
            yield return authRedirectStep;
            yield break;
        }

        if (error is not null)
        {
            authRedirectStep.Status = FlowStepStatus.Failed;
            authRedirectStep.CompletedAt = DateTime.UtcNow;
            var (causes, fix) = ErrorGuidance.For(error);
            authRedirectStep.Error = new FlowError
            {
                ErrorCode = error,
                RawResponse = redirectResult.Query,
                PlainEnglishExplanation = $"The authorization server returned an error instead of a code: {queryParams["error_description"] ?? error}",
                LikelyCauses = causes,
                ActionableFix = fix,
            };
            yield return authRedirectStep;
            yield break;
        }

        if (string.IsNullOrEmpty(code))
        {
            authRedirectStep.Status = FlowStepStatus.Failed;
            authRedirectStep.CompletedAt = DateTime.UtcNow;
            authRedirectStep.Error = new FlowError
            {
                ErrorCode = "missing_code",
                RawResponse = redirectResult.Query,
                PlainEnglishExplanation = "The redirect completed without an authorization code or an error.",
                LikelyCauses = ["The provider returned its answer somewhere else, such as after '#' or in a form POST"],
                ActionableFix = "Compare the redirect above with your provider's documentation, and check that the code response type is enabled for this client.",
            };
            yield return authRedirectStep;
            yield break;
        }

        authRedirectStep.Status = FlowStepStatus.Success;
        authRedirectStep.CompletedAt = DateTime.UtcNow;
        yield return authRedirectStep;

        // Step 5: the client's popup notices the redirect and reads the code out of it — not a
        // network call, just AevumLux watching the browser and acting on the instruction the
        // IdP's redirect gave it. Shown as its own step so nothing here is left implied.
        var captureStep = new FlowStep
        {
            StepNumber = ++step,
            Title = "Client's popup captures the code",
            InYourApp = "Your step 2. Receive the code.\nDo: read code and state where the browser lands, and stop if state differs from the one you saved. Check state on error redirects too.\n• SPA: a /callback route reads them from the address, then removes them with history.replaceState.\n• Server web app: a callback endpoint receives them. ASP.NET's handler does this for you.\n• Desktop or mobile: receive the redirect on a 127.0.0.1 listener (localhost at Microsoft Entra) or a custom link scheme. Don't copy this popup.",
            Explanation = "AevumLux's popup window has been watching every navigation since it opened. It recognizes this one as going to the app's own redirect_uri, stops the browser from actually trying to load it (nothing is really listening there), and reads the code and state values straight out of the URL. This is entirely local — no network call.",
            Status = FlowStepStatus.Success,
            StartedAt = DateTime.UtcNow,
            CompletedAt = DateTime.UtcNow,
            ResponseExplanation = "The popup closes. AevumLux now holds the authorization code and is ready to exchange it.",
        };
        yield return captureStep;

        // Step 6: client sends the token exchange request.
        var exchangeRequestStep = new FlowStep
        {
            StepNumber = ++step,
            Title = "Client calls the token endpoint",
            InYourApp = "Your step 3. Exchange the code for tokens.\nYou need: token_endpoint, the code, your saved code_verifier, client_id and the same redirect_uri.\nDo: POST them as a form (application/x-www-form-urlencoded) with grant_type=authorization_code. The code works once.\n• SPA: use fetch, with no client secret. The provider must allow your origin (CORS): tick 'Check browser access' to see whether it does.\n• Server web app: call from the backend and add the client secret, in the body or a Basic header, as your provider expects.\n• Desktop or mobile: call it directly, with no client secret. Google is an exception: send the secret it issues, but don't treat it as secret.",
            Explanation = "AevumLux sends the authorization code plus the original code_verifier directly to the token endpoint — server-to-server this time, not through the browser.",
            Status = FlowStepStatus.InProgress,
            StartedAt = DateTime.UtcNow,
        };
        yield return exchangeRequestStep;

        var formValues = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = provider.RedirectUri,
            ["client_id"] = provider.ClientId,
            ["code_verifier"] = codeVerifier,
        };

        var exchangeParameters = new List<ParameterExplanation>
        {
            Explain("grant_type_authorization_code", "authorization_code", "grant_type"),
            Explain("code", code),
            Explain("redirect_uri", provider.RedirectUri),
            Explain("client_id", provider.ClientId),
            Explain("code_verifier", codeVerifier),
        };

        // A confidential client authenticates on this request as well as proving PKCE.
        if (!string.IsNullOrWhiteSpace(rawClientSecret))
        {
            formValues["client_secret"] = rawClientSecret;
            exchangeParameters.Add(Explain("client_secret", rawClientSecret));
            exchangeRequestStep.Explanation += " This is a confidential client, so it also sends its client_secret to prove which application is asking.";
        }

        // ExecuteTokenRequestAsync populates both Request and Response on the same step (it's
        // shared by flows that don't split request/response into separate steps) — here, only
        // the Request half belongs on this step; the Response is moved to its own step below so
        // the two aren't shown twice.
        var browserAccess = StartBrowserAccess(provider);
        await ExecuteTokenRequestAsync(exchangeRequestStep, discovery.TokenEndpoint!, provider, formValues, cancellationToken, exchangeParameters, browserAccess);
        var tokenResponse = exchangeRequestStep.Response;
        var tokenStatus = exchangeRequestStep.Status;
        var tokenError = exchangeRequestStep.Error;
        var tokenCompletedAt = exchangeRequestStep.CompletedAt;

        exchangeRequestStep.Response = null;
        exchangeRequestStep.Status = FlowStepStatus.Success;
        exchangeRequestStep.Error = null;
        exchangeRequestStep.ResponseExplanation = null;
        yield return exchangeRequestStep;

        // Step 7: the IdP validates the code_verifier and responds with tokens.
        var tokenResponseStep = new FlowStep
        {
            StepNumber = ++step,
            Title = "Identity provider validates and issues tokens",
            InYourApp = tokenStatus != FlowStepStatus.Success ? null : "You get: access_token, and depending on scope id_token and refresh_token.\nDo: send the access token to your API as 'Authorization: Bearer <token>'. Don't build app logic on its contents: it is meant for the API.\n• SPA: keep tokens in memory or let a backend hold them. oidc-client-ts uses sessionStorage unless you set userStore to a WebStorageStateStore over InMemoryWebStorage (a page reload then signs in again).\n• Server web app: keep them on the server and give the browser only your own session cookie. ASP.NET's SaveTokens puts them in that encrypted cookie; set a SessionStore to keep them on the server.\n• Desktop or mobile: keep the refresh token in the operating system's secure storage.",
            Explanation = "The server recomputes the code_challenge from the code_verifier AevumLux just sent and checks it matches what step 1 sent originally — proving this exchange is coming from the same client/session that started the flow. If it matches, it issues an access token (and a refresh token, if offline_access was requested and the server allows it).",
            Status = tokenStatus,
            StartedAt = tokenCompletedAt ?? DateTime.UtcNow,
            CompletedAt = tokenCompletedAt,
            Response = tokenResponse,
            Error = tokenError,
            ResponseExplanation = tokenStatus == FlowStepStatus.Success
                ? "The token endpoint returned a valid token response."
                : null,
        };
        AnnotateTokenResponseParameters(tokenResponseStep.Response);
        tokenResponseStep.BrowserAccess = await CompleteBrowserAccessAsync(browserAccess, provider, discovery, tokenResponse?.Body, cancellationToken);
        yield return tokenResponseStep;

        // Step 8: with openid, the client must check the ID token before trusting who signed in.
        if (nonce is not null && tokenStatus == FlowStepStatus.Success)
            yield return await ValidateIdTokenAsync(++step, "Your step 4.", tokenResponse?.Body, discovery, provider.ClientId, nonce, cancellationToken);
    }

    /// <summary>Only the sign-in itself must return an ID token; in other token responses it is optional.</summary>
    private static bool HasIdToken(string? tokenResponseBody)
    {
        try
        {
            using var doc = JsonDocument.Parse(tokenResponseBody ?? "{}");
            return doc.RootElement.ValueKind == JsonValueKind.Object && !string.IsNullOrEmpty(ReadString(doc.RootElement, "id_token"));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>A null <paramref name="nonce"/> means the flow sent none, so there is none to compare.</summary>
    private async Task<FlowStep> ValidateIdTokenAsync(
        int stepNumber, string yourStep, string? tokenResponseBody, DiscoveryDocument discovery, string clientId, string? nonce, CancellationToken cancellationToken)
    {
        var checks = nonce is null ? "signature, issuer, audience and expiry" : "signature, issuer, audience, expiry and nonce";
        var step = new FlowStep
        {
            StepNumber = stepNumber,
            Title = "Client validates the ID token",
            InYourApp = $"{yourStep} Find out who signed in.\nYou need: id_token, jwks_uri, your issuer and your client_id{(nonce is null ? "" : ", and the saved nonce")}.\nDo: check the signature with the provider's keys, that {(nonce is null ? "iss and aud" : "iss, aud and nonce")} match, and that exp is in the future. If the token has azp, it must be your client_id (or another client of yours that you trust, as with Google mobile apps); if aud names other applications too, azp must be there. Let a library do it. Then recognise the user by iss + sub and start your own session.",
            Explanation = $"The ID token says who signed in. Before believing it, AevumLux fetches the provider's public keys and checks the {checks} (OpenID Connect Core 3.1.3.7).",
            Status = FlowStepStatus.Failed,
            StartedAt = DateTime.UtcNow,
            Request = new HttpRequestDetail { Method = "GET", Url = discovery.JwksUri ?? string.Empty },
        };

        // The right-hand card only renders when there is a response.
        var response = new HttpResponseDetail();
        step.Response = response;
        var problems = new List<string>();

        try
        {
            using var doc = JsonDocument.Parse(tokenResponseBody ?? "{}");
            var idToken = doc.RootElement.TryGetProperty("id_token", out var id) ? id.GetString() : null;
            if (string.IsNullOrEmpty(idToken))
                problems.Add("openid was requested, but the token response has no id_token.");
            else if (string.IsNullOrWhiteSpace(discovery.JwksUri) || string.IsNullOrWhiteSpace(discovery.Issuer))
                problems.Add("The discovery document has no jwks_uri or issuer to check against.");
            else
            {
                var accessToken = doc.RootElement.TryGetProperty("access_token", out var at) ? at.GetString() : null;
                var result = await _tokenValidationService.ValidateAsync(idToken, discovery.JwksUri, discovery.Issuer, clientId, cancellationToken);
                response.StatusCode = 200;
                problems.AddRange(result.Checks.Where(c => c.Failed).Select(c => $"{c.Name}: {c.FailureReason}"));

                var jwt = new JwtSecurityTokenHandler().ReadJwtToken(idToken);
                response.Body = JsonSerializer.Serialize(
                    jwt.Payload.ToDictionary(c => c.Key, c => c.Value), new JsonSerializerOptions { WriteIndented = true });
                foreach (var name in new[] { "iss", "aud", "azp", "sub", "exp", "nonce", "at_hash" })
                {
                    // The nonce row says it was compared, which only a flow that sent one can do.
                    if ((name != "nonce" || nonce is not null) && jwt.Payload.TryGetValue(name, out var value))
                        response.Parameters.Add(Explain("claim_" + name, name == "aud" ? string.Join(", ", jwt.Audiences) : value?.ToString() ?? string.Empty, name));
                }

                // OpenID Connect Core 3.1.3.7: finding your client_id in aud is not enough.
                var authorizedParty = jwt.Payload.TryGetValue("azp", out var azp) ? azp?.ToString() : null;
                if (authorizedParty is not null && authorizedParty != clientId)
                    problems.Add($"azp: the ID token was issued to '{authorizedParty}', not to '{clientId}'.");
                else if (authorizedParty is null && jwt.Audiences.Count() > 1)
                    problems.Add("aud: the ID token also names other applications, and has no azp saying it was issued to this one.");

                if (nonce is not null && (!jwt.Payload.TryGetValue("nonce", out var returnedNonce) || returnedNonce?.ToString() != nonce))
                    problems.Add("Nonce: the ID token doesn't carry the nonce sent with this login.");
                if (jwt.Payload.TryGetValue("at_hash", out var atHash) && accessToken is not null && atHash?.ToString() != AccessTokenHash(accessToken, jwt.Header.Alg))
                    problems.Add("at_hash: the ID token doesn't belong to this access token.");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or ArgumentException or InvalidOperationException)
        {
            problems.Add(ex.Message);
        }

        step.CompletedAt = DateTime.UtcNow;
        if (problems.Count == 0)
        {
            step.Status = FlowStepStatus.Success;
            step.ResponseExplanation = $"ID token accepted: {checks} all check out. The claims below are the decoded token, not the key endpoint's reply.";
        }
        else
        {
            step.Error = new FlowError
            {
                ErrorCode = "invalid_id_token",
                RawResponse = response.Body ?? string.Empty,
                PlainEnglishExplanation = "The ID token must be rejected. " + string.Join(" ", problems),
                LikelyCauses = ["The issuer or client ID entered here doesn't match the token", "The token was signed with a key that isn't in the provider's JWKS", "The token has expired, or this PC's clock is wrong"],
                ActionableFix = "Don't treat the user as signed in. Compare the claims with the provider's settings.",
            };
        }

        return step;
    }

    /// <summary>at_hash: the left half of the access token's hash, sized by the ID token's algorithm.</summary>
    private static string AccessTokenHash(string accessToken, string algorithm)
    {
        var bytes = Encoding.ASCII.GetBytes(accessToken);
        var hash = algorithm.EndsWith("512") ? SHA512.HashData(bytes)
            : algorithm.EndsWith("384") ? SHA384.HashData(bytes)
            : SHA256.HashData(bytes);
        return Convert.ToBase64String(hash, 0, hash.Length / 2).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>
    /// Waits until the authorize request is answered. A refusal may leave the provider's error page
    /// open, so then it also waits for the user to close it.
    /// </summary>
    private static async Task<AuthorizeRequestRejectedException?> WaitForRejectionAsync(
        Task<Uri> redirectTask, Task<int> authorizeStatus, Task pageShown, Task pageFailed, CancellationToken cancellationToken)
    {
        // No timer: a slow provider that refuses late is still a refusal. A browser that reports
        // nothing ends with a page, a failed load, a redirect or the window being closed.
        await Task.WhenAny(redirectTask, authorizeStatus, pageShown, pageFailed, Task.Delay(Timeout.Infinite, cancellationToken));
        if (authorizeStatus.IsCompletedSuccessfully && authorizeStatus.Result >= 400)
            await Task.WhenAny(redirectTask);
        // Otherwise a cancelled run would read as an accepted request.
        cancellationToken.ThrowIfCancellationRequested();

        return redirectTask.IsFaulted ? redirectTask.Exception?.InnerException as AuthorizeRequestRejectedException : null;
    }

    private static void CompleteLoginPageStep(FlowStep step, bool pageWasShown, string? loadFailure = null, Exception? windowEnded = null)
    {
        step.CompletedAt = DateTime.UtcNow;
        if (loadFailure is not null)
        {
            step.Status = FlowStepStatus.Failed;
            step.Error = new FlowError
            {
                ErrorCode = "page_load_failed",
                RawResponse = loadFailure,
                PlainEnglishExplanation = $"The browser could not load the provider's page ({loadFailure}).",
                LikelyCauses = ["The provider is not running or not reachable from this computer", "The issuer or authorization address is wrong", "A firewall, proxy or VPN is blocking it"],
                ActionableFix = "Check the address and that the provider is running, then close the sign-in window to end this run and try again.",
            };
            return;
        }

        if (!pageWasShown)
        {
            step.Status = FlowStepStatus.Skipped;
            if (windowEnded is not null)
            {
                step.ResponseExplanation = windowEnded is BrowserUnavailableException
                    ? "The embedded browser could not start, so no page appeared."
                    : "The sign-in window was closed before any page appeared.";
                return;
            }

            step.ResponseExplanation = "No login page appeared. Usually the provider already had a session in this browser, or it answered with an error straight away (see the redirect below).";
            return;
        }

        step.Status = FlowStepStatus.Success;
        step.Response = new HttpResponseDetail { StatusCode = 200, Body = "(HTML page from the provider — not an OAuth response, so there are no fields to break down)" };
        step.ResponseExplanation = UnreportedStatusNote + " The provider showed a page of its own. Whether it is a sign-in page is clear from what happens next: if it is, the following step shows the form being submitted. AevumLux does not build or control this page, and OAuth does not define how it works.";
    }

    /// <summary>Why the sign-in window ended without bringing the browser back to the redirect URI.</summary>
    private static FlowError RedirectCaptureError(Exception? exception) => exception switch
    {
        BrowserUnavailableException => new FlowError
        {
            ErrorCode = "browser_unavailable",
            RawResponse = exception.Message,
            PlainEnglishExplanation = "The embedded browser could not start, so no sign-in page was shown. This is a problem on this computer, not with the provider.",
            LikelyCauses = ["The Microsoft Edge WebView2 Runtime is not installed or is damaged", "The runtime was updated while AevumLux was open"],
            ActionableFix = "Install or repair the WebView2 Runtime (the Evergreen installer from Microsoft), restart AevumLux and run it again.",
        },
        _ => new FlowError
        {
            ErrorCode = "redirect_capture_failed",
            RawResponse = exception?.Message ?? string.Empty,
            PlainEnglishExplanation = exception is OperationCanceledException
                ? "The sign-in window was closed before sign-in finished."
                : "The browser popup ended without reaching the redirect URI.",
            LikelyCauses = ["The window was closed before sign-in finished", "The provider showed an error page instead of redirecting back", "The provider redirected to an address other than the Redirect URI entered here"],
            ActionableFix = "Run it again and read what the sign-in window says. Check that the Redirect URI here is the one registered at your provider.",
        },
    };

    /// <summary>A page appeared, but no form was submitted and the browser never came back, so it may have been an error page.</summary>
    private static void MarkPageAsNotSignIn(FlowStep step)
    {
        step.Status = FlowStepStatus.Failed;
        step.ResponseExplanation = "A page was shown, but nobody signed in and the provider never sent the browser back, so it may not have been a sign-in page. If the window showed an error, that is the provider's reason: check the redirect URI and client ID first.";
    }

    private static void CompleteCredentialStep(FlowStep step, bool pageWasShown)
    {
        step.CompletedAt = DateTime.UtcNow;
        if (step.Request is not null)
        {
            step.Status = FlowStepStatus.Success;
            return;
        }

        step.Status = FlowStepStatus.Skipped;
        step.ResponseExplanation = pageWasShown
            ? "The sign-in form's request wasn't captured. Many providers send it to a different address from the one AevumLux watches."
            : "No login page appeared, so nothing was typed or sent.";
    }

    /// <summary>Adds explanations for the username/password fields captured from a real login-page POST.</summary>
    private static void AnnotateLoginSubmissionParameters(HttpRequestDetail? request)
    {
        if (request?.Body is null)
            return;

        var form = HttpUtility.ParseQueryString(request.Body);
        if (form["username"] is not null)
            request.Parameters.Add(Explain("username", form["username"] ?? string.Empty));
        if (form["password"] is not null)
            request.Parameters.Add(Explain("password", "••••••••"));
        foreach (string? key in form.AllKeys)
        {
            if (key is null || key is "username" or "password")
                continue;
            request.Parameters.Add(Explain(key == "decline" ? "decline" : "carried_forward", form[key] ?? string.Empty, key));
        }
    }

    /// <summary>Adds explanations for the standard OAuth token-response fields, when present.</summary>
    private static void AnnotateTokenResponseParameters(HttpResponseDetail? response)
    {
        if (response?.Body is null)
            return;

        try
        {
            using var doc = JsonDocument.Parse(response.Body);
            var root = doc.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
                return;

            void AddIfPresent(string jsonName, string explanationKey)
            {
                if (root.TryGetProperty(jsonName, out var value))
                {
                    var display = value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.ToString();
                    response.Parameters.Add(Explain(explanationKey, display, jsonName));
                }
            }

            AddIfPresent("access_token", "access_token");
            AddIfPresent("refresh_token", "refresh_token");
            AddIfPresent("id_token", "id_token");
            AddIfPresent("token_type", "token_type");
            AddIfPresent("expires_in", "expires_in");
            AddIfPresent("scope", "scope_granted");
        }
        catch (JsonException)
        {
            // Not a parseable token response (e.g. an error body) — nothing to annotate.
        }
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<FlowStep> SimulateClientCredentialsAsync(
        OidcProvider provider,
        DiscoveryDocument discovery,
        string rawClientSecret,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Guard.AgainstNull(provider, nameof(provider));
        Guard.AgainstNull(discovery, nameof(discovery));

        if (string.IsNullOrWhiteSpace(discovery.TokenEndpoint))
            throw new InvalidOperationException("The discovery document has no token_endpoint.");

        var requestStep = new FlowStep
        {
            StepNumber = 1,
            Title = "Client calls the token endpoint",
            InYourApp = "Your step 1. Ask for a token as the application. There is no user.\nYou need: token_endpoint (from discovery), client_id, client_secret and the scope for the API. Some providers also need an audience (Auth0) or a scope ending in /.default (Microsoft Entra).\nDo: POST a form with grant_type=client_credentials from your server, with the secret in the body or a Basic header, as your provider expects. Load the secret from configuration or a secret store, never from source code.\nNever do this from a SPA, desktop or mobile app: anyone could read the secret.",
            Explanation = "AevumLux authenticates as itself, using its own client ID and secret, directly against the token endpoint. There's no user and no browser involved.",
            Status = FlowStepStatus.InProgress,
            StartedAt = DateTime.UtcNow,
        };
        yield return requestStep;

        var formValues = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = provider.ClientId,
            ["client_secret"] = rawClientSecret,
        };

        if (!string.IsNullOrWhiteSpace(provider.Scopes))
            formValues["scope"] = provider.Scopes;

        var parameters = new List<ParameterExplanation>
        {
            Explain("grant_type_client_credentials", "client_credentials", "grant_type"),
            Explain("client_id", provider.ClientId),
            Explain("client_secret", rawClientSecret),
        };
        if (!string.IsNullOrWhiteSpace(provider.Scopes))
            parameters.Add(Explain("scope", provider.Scopes));

        await ExecuteTokenRequestAsync(requestStep, discovery.TokenEndpoint!, provider, formValues, cancellationToken, parameters);
        var response = requestStep.Response;
        var status = requestStep.Status;
        var error = requestStep.Error;
        var completedAt = requestStep.CompletedAt;

        requestStep.Response = null;
        requestStep.Status = FlowStepStatus.Success;
        requestStep.Error = null;
        requestStep.ResponseExplanation = null;
        yield return requestStep;

        var responseStep = new FlowStep
        {
            StepNumber = 2,
            Title = "Identity provider validates and issues tokens",
            InYourApp = status != FlowStepStatus.Success ? null : "Your step 2. Use the token.\nYou get: access_token and expires_in. Normally no refresh_token and no id_token.\nDo: send it to the API as 'Authorization: Bearer <token>'. Cache it and reuse it until shortly before it expires, then repeat your step 1.",
            Explanation = "The server checks the client_id/client_secret pair against what's registered. If they match, it issues an access token directly — there's no separate authorization step, because there's no user to authorize anything on behalf of.",
            Status = status,
            StartedAt = completedAt ?? DateTime.UtcNow,
            CompletedAt = completedAt,
            Response = response,
            Error = error,
            ResponseExplanation = status == FlowStepStatus.Success ? "The token endpoint returned a valid token response." : null,
        };
        AnnotateTokenResponseParameters(responseStep.Response);
        yield return responseStep;
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<FlowStep> SimulateDeviceCodeAsync(
        OidcProvider provider,
        DiscoveryDocument discovery,
        string rawClientSecret,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Guard.AgainstNull(provider, nameof(provider));
        Guard.AgainstNull(discovery, nameof(discovery));

        if (string.IsNullOrWhiteSpace(discovery.TokenEndpoint))
            throw new InvalidOperationException("The discovery document has no token_endpoint.");

        if (string.IsNullOrWhiteSpace(discovery.DeviceAuthorizationEndpoint))
            throw new InvalidOperationException("The discovery document has no device_authorization_endpoint, so this provider doesn't offer Device Code.");

        var deviceAuthorizationEndpoint = discovery.DeviceAuthorizationEndpoint;
        var step = 0;

        // Step 1: client requests a device_code + user_code pair.
        var deviceRequestStep = new FlowStep
        {
            StepNumber = ++step,
            Title = "Client calls the device authorization endpoint",
            InYourApp = "Your step 1. Ask for a code pair.\nYou need: device_authorization_endpoint (from discovery), client_id and scope. Device flow usually has to be enabled for the client at your provider.\nDo: POST client_id and scope as a form. Most device clients are public; a confidential one adds client_secret here and when polling.",
            Explanation = "AevumLux (standing in for a device with no easy way to type a password — a CLI, a TV, a set-top box) asks the server for a device_code and a short user_code, without any user interaction yet.",
            Status = FlowStepStatus.InProgress,
            StartedAt = DateTime.UtcNow,
        };
        yield return deviceRequestStep;

        var deviceFormValues = new Dictionary<string, string>
        {
            ["client_id"] = provider.ClientId,
        };
        if (!string.IsNullOrWhiteSpace(provider.Scopes))
            deviceFormValues["scope"] = provider.Scopes;

        // Only a confidential client has a secret; it then authenticates here and on every poll.
        var hasSecret = !string.IsNullOrWhiteSpace(rawClientSecret);
        if (hasSecret)
            deviceFormValues["client_secret"] = rawClientSecret;
        var signInExtras = ExtraParameters.Parse(provider.SignInParameters);
        foreach (var (name, value) in signInExtras)
            deviceFormValues[name] = value;
        var deviceAuthorizationHeader = TakeBasicAuthorization(provider, deviceFormValues);

        deviceRequestStep.Request = new HttpRequestDetail
        {
            Method = "POST",
            Url = deviceAuthorizationEndpoint,
            Headers = new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded" },
            Body = string.Join("&", deviceFormValues.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}")),
            Parameters =
            [
                Explain("client_id", provider.ClientId),
                .. hasSecret ? [Explain("client_secret", rawClientSecret)] : Array.Empty<ParameterExplanation>(),
                .. string.IsNullOrWhiteSpace(provider.Scopes)
                    ? Array.Empty<ParameterExplanation>()
                    : [Explain("scope", provider.Scopes)],
                .. signInExtras.Select(ExplainExtra),
            ],
        };

        ShowBasicAuthorization(deviceRequestStep.Request, deviceAuthorizationHeader);

        string? deviceCode = null;
        string? userCode = null;
        string? verificationUri = null;
        // RFC 8628 §3.2: wait "interval" seconds between polls, 5 if the server doesn't say.
        var pollInterval = TimeSpan.FromSeconds(5);
        var codeLifetime = TimeSpan.FromMinutes(5);
        HttpResponseDetail? deviceResponse = null;
        FlowStepStatus deviceStatus;
        FlowError? deviceError = null;

        try
        {
            using var content = new FormUrlEncodedContent(deviceFormValues);
            using var message = new HttpRequestMessage(HttpMethod.Post, deviceAuthorizationEndpoint) { Content = content };
            if (deviceAuthorizationHeader is not null)
                message.Headers.TryAddWithoutValidation("Authorization", deviceAuthorizationHeader);
            using var response = await _httpClient.SendAsync(message, cancellationToken);
            var rawBody = await response.Content.ReadAsStringAsync(cancellationToken);

            deviceResponse = new HttpResponseDetail
            {
                StatusCode = (int)response.StatusCode,
                ReasonPhrase = response.ReasonPhrase ?? string.Empty,
                Body = rawBody,
            };

            if (!response.IsSuccessStatusCode)
            {
                deviceStatus = FlowStepStatus.Failed;
                deviceError = ParseOAuthError(rawBody);
            }
            else
            {
                using var doc = JsonDocument.Parse(rawBody);
                var root = doc.RootElement;
                deviceCode = ReadString(root, "device_code");
                userCode = ReadString(root, "user_code");
                // Deliberately the plain verification_uri, not verification_uri_complete — a
                // real device-code flow has the person type the user_code in by hand on their
                // own device, which is the entire reason this flow exists. Auto-filling it via
                // the complete URI would skip the step Flow Simulator exists to demonstrate.
                // Google names it verification_url, from before RFC 8628 settled on verification_uri.
                var verificationName = root.TryGetProperty("verification_uri", out _) ? "verification_uri" : "verification_url";
                verificationUri = ReadString(root, verificationName);

                deviceResponse.Parameters.Add(Explain("device_code", deviceCode ?? string.Empty));
                deviceResponse.Parameters.Add(Explain("user_code", userCode ?? string.Empty));
                deviceResponse.Parameters.Add(Explain("verification_uri", verificationUri ?? string.Empty, verificationName));
                if (root.TryGetProperty("interval", out var interval) && LooseNumbers.TryReadSeconds(interval, out var intervalSeconds))
                    pollInterval = TimeSpan.FromSeconds(intervalSeconds);
                if (root.TryGetProperty("expires_in", out var lifetime) && LooseNumbers.TryReadSeconds(lifetime, out var lifetimeSeconds))
                    codeLifetime = TimeSpan.FromSeconds(lifetimeSeconds);
                if (root.TryGetProperty("expires_in", out var deviceExpiresIn))
                    deviceResponse.Parameters.Add(Explain("expires_in_device", deviceExpiresIn.ToString(), "expires_in"));

                deviceStatus = FlowStepStatus.Success;

                if (deviceCode is null || userCode is null || verificationUri is null)
                {
                    deviceStatus = FlowStepStatus.Failed;
                    deviceError = InvalidDeviceResponse(rawBody);
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Not JSON, or not shaped like a device authorization response.
            deviceStatus = FlowStepStatus.Failed;
            deviceError = InvalidDeviceResponse(deviceResponse?.Body ?? ex.Message);
        }
        catch (HttpRequestException ex)
        {
            deviceStatus = FlowStepStatus.Failed;
            deviceError = new FlowError
            {
                ErrorCode = "connection_failed",
                RawResponse = ex.Message,
                PlainEnglishExplanation = $"Could not reach the device authorization endpoint: {ex.Message}",
                LikelyCauses = ["The provider isn't running, or this PC can't reach it", "The address in the discovery document is wrong", "The server's TLS certificate isn't trusted by this PC"],
                ActionableFix = "Check the Issuer URL and your network. For the bundled test IdP, check that it is running.",
            };
        }

        deviceRequestStep.Status = FlowStepStatus.Success;
        deviceRequestStep.CompletedAt = DateTime.UtcNow;
        yield return deviceRequestStep;

        // Step 2: the IdP responds with the device_code/user_code pair.
        var deviceResponseStep = new FlowStep
        {
            StepNumber = ++step,
            Title = "Identity provider issues the device and user codes",
            InYourApp = deviceStatus != FlowStepStatus.Success ? null : "You get: device_code, user_code, verification_uri, expires_in and sometimes interval.\nDo: keep device_code to yourself.",
            Explanation = deviceStatus == FlowStepStatus.Success
                ? $"The server returns a device_code (kept secret, used by AevumLux to poll) and a user_code (shown to the person, who enters it at {verificationUri})."
                : "The device authorization request failed.",
            Status = deviceStatus,
            StartedAt = DateTime.UtcNow,
            CompletedAt = DateTime.UtcNow,
            Response = deviceResponse,
            Error = deviceError,
        };
        yield return deviceResponseStep;

        if (deviceStatus == FlowStepStatus.Failed)
            yield break;

        // Step 3: the client shows the person the verification page to sign in and approve.
        var userCodeStep = new FlowStep
        {
            StepNumber = ++step,
            Title = "Client opens the verification page for the user",
            InYourApp = "Your step 2. Tell the person where to go.\nDo: show verification_uri (Google calls it verification_url) and user_code, in the terminal or on the screen. If the provider returns verification_uri_complete, you can show it as a QR code. The login page itself is the provider's: nothing to build.",
            Explanation = $"In a real flow, the person would visit the verification URL on a genuinely separate device with a browser (their phone, a nearby PC) — the device asking for approval (a TV, a CLI) typically has no keyboard to type a code into. This simulation doesn't involve a second physical device: AevumLux is standing in for both, and opens the verification page itself in a popup right now. Sign in there (a test scenario shows its test credentials on the page), and when it asks for a code, type in this one: {userCode}. With the test IdP the window then closes by itself. With another provider, close it once you have approved: polling starts when it closes.",
            Status = FlowStepStatus.InProgress,
            StartedAt = DateTime.UtcNow,
            Request = new HttpRequestDetail { Method = "GET", Url = verificationUri ?? string.Empty },
        };
        yield return userCodeStep;

        try
        {
            await _redirectHandler.ShowInteractivePageAsync(new Uri(verificationUri!), cancellationToken);
            userCodeStep.Status = FlowStepStatus.Success;
            userCodeStep.ResponseExplanation = "The verification popup was closed. If you signed in with the correct test credentials and typed the right code, the poll below will pick up the approval.";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            userCodeStep.Status = FlowStepStatus.Failed;
            userCodeStep.Explanation += $" The popup could not be shown: open {verificationUri} yourself and enter the code. Polling continues meanwhile.";
        }
        finally
        {
            userCodeStep.CompletedAt = DateTime.UtcNow;
        }
        yield return userCodeStep;

        // Step 4+: poll the token endpoint until approved (or timeout). Each attempt is its own
        // request step followed by its own response step, so a slow_down/authorization_pending
        // sequence is visible attempt by attempt instead of one card silently updating in place.
        var pollFormValues = new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            ["device_code"] = deviceCode!,
            ["client_id"] = provider.ClientId,
        };

        if (hasSecret)
            pollFormValues["client_secret"] = rawClientSecret;
        var tokenExtras = ExtraParameters.Parse(provider.TokenParameters);
        foreach (var (name, value) in tokenExtras)
            pollFormValues[name] = value;
        var pollAuthorizationHeader = TakeBasicAuthorization(provider, pollFormValues);

        // Like a real client, poll until the code expires. The Cancel button ends the run sooner.
        var deadline = DateTime.UtcNow + codeLifetime;
        // The first attempt gets its own two cards; later "still pending" attempts all update
        // one card (same StepNumber), so they don't bury the rest of the flow.
        var pendingStepNumber = 0;
        var attempts = 0;
        while (DateTime.UtcNow + pollInterval < deadline)
        {
            var attempt = ++attempts;
            await Task.Delay(pollInterval, cancellationToken);

            var isFirst = attempt == 1;

            var pollRequestStep = new FlowStep
            {
                StepNumber = isFirst ? ++step : pendingStepNumber,
                Title = $"Client polls the token endpoint (attempt {attempt})",
                InYourApp = "Your step 3. Poll while the person signs in.\nYou need: token_endpoint, device_code and client_id. Confidential clients also authenticate here, and Google requires the client_secret it issues.\nDo: POST grant_type=urn:ietf:params:oauth:grant-type:device_code every interval seconds (5 if none is given). authorization_pending: keep waiting. slow_down: add 5 seconds. access_denied, expired_token or any other error: stop.",
                Explanation = $"While waiting for the user to approve, AevumLux polls the token endpoint with the device_code every {pollInterval.TotalSeconds:0} seconds (the server's interval, or 5 if it gives none, plus 5 each time it answers slow_down).",
                Status = FlowStepStatus.InProgress,
                StartedAt = DateTime.UtcNow,
                Request = new HttpRequestDetail
                {
                    Method = "POST",
                    Url = discovery.TokenEndpoint,
                    Headers = new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded" },
                    Body = string.Join("&", pollFormValues.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}")),
                    Parameters =
                    [
                        Explain("grant_type_device_code", "urn:ietf:params:oauth:grant-type:device_code", "grant_type"),
                        Explain("device_code", deviceCode ?? string.Empty),
                        Explain("client_id", provider.ClientId),
                        .. hasSecret ? [Explain("client_secret", rawClientSecret)] : Array.Empty<ParameterExplanation>(),
                        .. tokenExtras.Select(ExplainExtra),
                    ],
                },
            };
            ShowBasicAuthorization(pollRequestStep.Request, pollAuthorizationHeader);
            if (isFirst)
                yield return pollRequestStep;

            using var content = new FormUrlEncodedContent(pollFormValues);
            using var message = new HttpRequestMessage(HttpMethod.Post, discovery.TokenEndpoint) { Content = content };
            if (pollAuthorizationHeader is not null)
                message.Headers.TryAddWithoutValidation("Authorization", pollAuthorizationHeader);
            HttpResponseMessage? response = null;
            var rawBody = string.Empty;
            string? networkError = null;
            try
            {
                response = await _httpClient.SendAsync(message, cancellationToken);
                rawBody = await response.Content.ReadAsStringAsync(cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                networkError = ex.Message;
            }

            if (response is null)
            {
                pollRequestStep.Status = FlowStepStatus.Failed;
                pollRequestStep.CompletedAt = DateTime.UtcNow;
                yield return pollRequestStep;
                yield return new FlowStep
                {
                    StepNumber = ++step,
                    Title = "The poll could not reach the identity provider",
                    InYourApp = "A network error is not an answer from the server. Your app may retry a few times, then stop and tell the person.",
                    Explanation = $"The request to the token endpoint failed: {networkError}",
                    Status = FlowStepStatus.Failed,
                    StartedAt = DateTime.UtcNow,
                    CompletedAt = DateTime.UtcNow,
                };
                yield break;
            }

            using var _ = response;
            pollRequestStep.Status = FlowStepStatus.Success;
            pollRequestStep.CompletedAt = DateTime.UtcNow;
            if (isFirst)
                yield return pollRequestStep;

            var pollResponse = new HttpResponseDetail
            {
                StatusCode = (int)response.StatusCode,
                ReasonPhrase = response.ReasonPhrase ?? string.Empty,
                Body = rawBody,
            };

            if (response.IsSuccessStatusCode)
            {
                AnnotateTokenResponseParameters(pollResponse);
                var pollResponseStep = new FlowStep
                {
                    StepNumber = ++step,
                    Title = "Identity provider confirms approval and issues tokens",
                    InYourApp = "Your step 4. Use the tokens.\nDo: stop polling and store them in the operating system's secure storage. Send the access token to your API as 'Authorization: Bearer <token>'.\nIf you got an id_token, check its signature, iss, aud and exp (this flow has no nonce), then recognise the user by iss + sub.",
                    Explanation = $"Approved after {attempt} poll(s). The server returned a valid token response.",
                    Status = FlowStepStatus.Success,
                    StartedAt = DateTime.UtcNow,
                    CompletedAt = DateTime.UtcNow,
                    Response = pollResponse,
                    ResponseExplanation = "The token endpoint returned a valid token response.",
                };
                yield return pollResponseStep;
                if (HasIdToken(rawBody))
                    yield return await ValidateIdTokenAsync(++step, "Your step 5.", rawBody, discovery, provider.ClientId, null, cancellationToken);
                yield break;
            }

            var error = ParseOAuthError(rawBody);
            var stillPending = error.ErrorCode is "authorization_pending" or "slow_down";
            if (error.ErrorCode == "slow_down")
                pollInterval += TimeSpan.FromSeconds(5);

            if (!isFirst && stillPending)
            {
                if (pendingStepNumber == 0)
                    pendingStepNumber = ++step;

                yield return new FlowStep
                {
                    StepNumber = pendingStepNumber,
                    Title = $"Still waiting for approval (attempt {attempt})",
                    Explanation = pollRequestStep.Explanation,
                    Status = FlowStepStatus.Success,
                    StartedAt = pollRequestStep.StartedAt,
                    CompletedAt = DateTime.UtcNow,
                    Request = pollRequestStep.Request,
                    Response = pollResponse,
                    ResponseExplanation = "Not approved yet. This card updates with each new attempt. Polling goes on until the code expires, as a real device would; press Cancel to stop.",
                };
                continue;
            }

            var thisPollResponseStep = new FlowStep
            {
                StepNumber = ++step,
                Title = stillPending ? "Identity provider reports approval still pending" : "Identity provider rejects the poll",
                InYourApp = stillPending ? null : "Stop polling on access_denied, expired_token or any other error, and tell the person.",
                Status = stillPending ? FlowStepStatus.Success : FlowStepStatus.Failed,
                StartedAt = DateTime.UtcNow,
                CompletedAt = DateTime.UtcNow,
                Response = pollResponse,
                ResponseExplanation = stillPending ? "Not approved yet — AevumLux will wait and poll again." : null,
                Error = stillPending ? null : error,
            };
            yield return thisPollResponseStep;

            if (!stillPending)
                yield break;
        }

        var timeoutStep = new FlowStep
        {
            StepNumber = ++step,
            Title = "Polling gave up",
            InYourApp = "Stop polling when expires_in has passed. Tell the person the code expired and offer to start again at your step 1.",
            Status = FlowStepStatus.Failed,
            StartedAt = DateTime.UtcNow,
            CompletedAt = DateTime.UtcNow,
            Error = new FlowError
            {
                ErrorCode = "polling_timeout",
                RawResponse = string.Empty,
                PlainEnglishExplanation = $"The code expired after {attempts} polls without approval ({codeLifetime.TotalMinutes:0.#} minutes after it was issued).",
                LikelyCauses = ["The sign-in wasn't finished in the verification window", "A different user code was typed"],
                ActionableFix = "Run the flow again and approve it, then close the window if it is still open.",
            },
        };
        yield return timeoutStep;
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<FlowStep> SimulateRefreshTokenAsync(
        OidcProvider provider,
        DiscoveryDocument discovery,
        string refreshToken,
        string rawClientSecret,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Guard.AgainstNull(provider, nameof(provider));
        Guard.AgainstNull(discovery, nameof(discovery));
        Guard.AgainstNullOrWhiteSpace(refreshToken, nameof(refreshToken));

        if (string.IsNullOrWhiteSpace(discovery.TokenEndpoint))
            throw new InvalidOperationException("The discovery document has no token_endpoint.");

        var requestStep = new FlowStep
        {
            StepNumber = 1,
            Title = "Client calls the token endpoint",
            InYourApp = "Your step 1. Renew without asking the user.\nYou need: token_endpoint, the refresh_token (from a login that asked for offline_access, or at Google sent access_type=offline), client_id, and client_secret for a confidential client (also for Google desktop clients).\nDo: POST grant_type=refresh_token shortly before the access token expires, or when your API answers 401. Run one refresh at a time: reusing an old refresh token can sign the user out.",
            Explanation = "AevumLux exchanges its refresh token for a new access token (and often a new refresh token) without involving the user or the browser again. This is how a long-lived session stays alive past the access token's short expiry.",
            Status = FlowStepStatus.InProgress,
            StartedAt = DateTime.UtcNow,
        };
        yield return requestStep;

        var formValues = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = provider.ClientId,
        };

        if (!string.IsNullOrWhiteSpace(rawClientSecret))
            formValues["client_secret"] = rawClientSecret;

        var parameters = new List<ParameterExplanation>
        {
            Explain("grant_type_refresh_token", "refresh_token", "grant_type"),
            Explain("refresh_token", refreshToken),
            Explain("client_id", provider.ClientId),
        };
        if (!string.IsNullOrWhiteSpace(rawClientSecret))
            parameters.Add(Explain("client_secret", rawClientSecret));
        if (!string.IsNullOrWhiteSpace(provider.Scopes))
        {
            formValues["scope"] = provider.Scopes;
            parameters.Add(Explain("scope_refresh", provider.Scopes, "scope"));
        }

        var browserAccess = StartBrowserAccess(provider);
        await ExecuteTokenRequestAsync(requestStep, discovery.TokenEndpoint!, provider, formValues, cancellationToken, parameters, browserAccess);
        var response = requestStep.Response;
        var status = requestStep.Status;
        var error = requestStep.Error;
        var completedAt = requestStep.CompletedAt;

        requestStep.Response = null;
        requestStep.Status = FlowStepStatus.Success;
        requestStep.Error = null;
        requestStep.ResponseExplanation = null;
        yield return requestStep;

        var responseStep = new FlowStep
        {
            StepNumber = 2,
            Title = "Identity provider validates and issues new tokens",
            InYourApp = status != FlowStepStatus.Success ? null : "Your step 2. Replace what you stored.\nDo: save the new access_token, and the new refresh_token if one is returned, over the old ones. On invalid_grant, send the user to sign in again.",
            Explanation = "The server checks that the refresh token is still valid. Some providers rotate refresh tokens: using one invalidates it, and the response includes a new one to use next time. Others return the same one again. If valid, it issues a fresh access token.",
            Status = status,
            StartedAt = completedAt ?? DateTime.UtcNow,
            CompletedAt = completedAt,
            Response = response,
            Error = error,
            ResponseExplanation = status == FlowStepStatus.Success ? "The token endpoint returned a valid token response." : null,
        };
        AnnotateTokenResponseParameters(responseStep.Response);
        responseStep.BrowserAccess = await CompleteBrowserAccessAsync(browserAccess, provider, discovery, response?.Body, cancellationToken);
        yield return responseStep;

        if (status == FlowStepStatus.Success && HasIdToken(response?.Body))
            yield return await ValidateIdTokenAsync(3, "Your step 3.", response?.Body, discovery, provider.ClientId, null, cancellationToken);
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<FlowStep> SimulateImplicitAsync(
        OidcProvider provider,
        DiscoveryDocument discovery,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Guard.AgainstNull(provider, nameof(provider));
        Guard.AgainstNull(discovery, nameof(discovery));

        if (string.IsNullOrWhiteSpace(discovery.AuthorizationEndpoint))
            throw new InvalidOperationException("The discovery document has no authorization_endpoint.");

        var state = GenerateRandomUrlSafeString(16);
        var step = 0;

        // Step 1: client sends the authorize request.
        var authorizeRequestStep = new FlowStep
        {
            StepNumber = ++step,
            Title = "Client calls the authorize endpoint",
            InYourApp = "Don't build this. It is here to help you recognise and debug an old app; use Authorization Code + PKCE for new work.\nWhat the old app does: sends the browser to authorization_endpoint with response_type=token, client_id, redirect_uri, scope and state. There is no code_challenge.",
            Explanation = "AevumLux opens the authorization endpoint with response_type=token in a browser popup. Instead of getting back a short-lived code to exchange, the server will put the access token directly in the redirect URL's fragment.",
            Status = FlowStepStatus.InProgress,
            StartedAt = DateTime.UtcNow,
        };
        yield return authorizeRequestStep;

        var signInExtras = ExtraParameters.Parse(provider.SignInParameters);
        var authorizeUrl = AddToQuery(BuildImplicitAuthorizeUrl(discovery.AuthorizationEndpoint!, provider, state), signInExtras);
        authorizeRequestStep.Request = new HttpRequestDetail
        {
            Method = "GET",
            Url = authorizeUrl.AbsoluteUri,
            Parameters =
            [
                Explain("response_type_token", "token", "response_type"),
                Explain("client_id", provider.ClientId),
                Explain("redirect_uri", provider.RedirectUri),
                Explain("scope", provider.Scopes),
                Explain("state", state),
                .. signInExtras.Select(ExplainExtra),
            ],
        };

        // Started here, before step 1 is finalized, so an outright rejection of this GET (e.g.
        // redirect_uri mismatch) — which the server can return before any login page ever shows
        // — is caught as step 1's own failure instead of a later step assuming success.
        var loginSubmissionChannel = Channel.CreateBounded<HttpRequestDetail>(1);

        var pageShown = new TaskCompletionSource();
        var pageFailed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var authorizeStatus = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        var redirectTask = _redirectHandler.CaptureRedirectAsync(
            authorizeUrl,
            provider.RedirectUri,
            onLoginSubmitted: request => loginSubmissionChannel.Writer.TryWrite(request),
            onPageShown: () => pageShown.TrySetResult(),
            onAuthorizeResponse: status => authorizeStatus.TrySetResult(status),
            onPageFailed: reason => pageFailed.TrySetResult(reason),
            cancellationToken);

        var rejection = await WaitForRejectionAsync(redirectTask, authorizeStatus.Task, pageShown.Task, pageFailed.Task, cancellationToken);
        if (rejection is not null)
        {
            authorizeRequestStep.Status = FlowStepStatus.Failed;
            authorizeRequestStep.CompletedAt = DateTime.UtcNow;
            authorizeRequestStep.Response = new HttpResponseDetail
            {
                StatusCode = rejection.StatusCode,
                Body = rejection.ResponseBody,
            };
            authorizeRequestStep.Error = new FlowError
            {
                ErrorCode = "authorize_request_rejected",
                RawResponse = rejection.ResponseBody,
                PlainEnglishExplanation = $"The server rejected the authorize request outright (HTTP {rejection.StatusCode}), before showing any login page. Your app would get no redirect back." + (rejection.ResponseBody.Length > 0 ? " The provider's reason is in the response below." : string.Empty),
                LikelyCauses = ["The redirect URI isn't registered for this client, or differs by a character (scheme, port, path or trailing slash)", "The client ID is wrong, or belongs to another tenant or environment", "The client isn't allowed this flow or one of the scopes"],
                ActionableFix = "Read the provider's reason in the response, then compare the client ID, redirect URI and scope with the app registration at your provider.",
            };
            yield return authorizeRequestStep;
            yield break;
        }

        authorizeRequestStep.Status = FlowStepStatus.Success;
        authorizeRequestStep.CompletedAt = DateTime.UtcNow;
        yield return authorizeRequestStep;

        // Step 2: the IdP responds with the login page.
        var loginPageStep = new FlowStep
        {
            StepNumber = ++step,
            Title = "Identity provider responds with the login page",
            InYourApp = "Nothing to build: the login page belongs to the identity provider.",
            Status = FlowStepStatus.InProgress,
            StartedAt = DateTime.UtcNow,
        };
        yield return loginPageStep;

        await Task.WhenAny(pageShown.Task, pageFailed.Task, redirectTask);
        CompleteLoginPageStep(loginPageStep, pageShown.Task.IsCompleted, pageFailed.Task.IsCompleted ? pageFailed.Task.Result : null, redirectTask.Exception?.InnerException);
        yield return loginPageStep;

        // Step 3: the user types credentials; the client's popup submits them.
        var credentialSubmitStep = new FlowStep
        {
            StepNumber = ++step,
            Title = "User types credentials, client submits them",
            InYourApp = "Nothing to write: the app never handles the password.",
            Explanation = "The person signing in types a username and password into the identity provider's login page and submits the form — a real POST, captured as it happens.",
            Status = FlowStepStatus.InProgress,
            StartedAt = DateTime.UtcNow,
        };
        yield return credentialSubmitStep;

        var loginSubmittedTask = loginSubmissionChannel.Reader.ReadAsync(cancellationToken).AsTask();

        var firstCompleted = await Task.WhenAny(redirectTask, loginSubmittedTask);
        if (firstCompleted == loginSubmittedTask && loginSubmittedTask.IsCompletedSuccessfully)
        {
            credentialSubmitStep.Request = loginSubmittedTask.Result;
            AnnotateLoginSubmissionParameters(credentialSubmitStep.Request);
        }

        Uri? redirectResult = null;
        Exception? redirectException = null;
        try
        {
            redirectResult = await redirectTask;
        }
        catch (Exception ex)
        {
            redirectException = ex;
        }

        if (credentialSubmitStep.Request is null && loginSubmittedTask.IsCompletedSuccessfully)
        {
            credentialSubmitStep.Request = loginSubmittedTask.Result;
            AnnotateLoginSubmissionParameters(credentialSubmitStep.Request);
        }

        if (redirectException is not null || redirectResult is null)
        {
            if (pageShown.Task.IsCompleted && credentialSubmitStep.Request is null)
            {
                MarkPageAsNotSignIn(loginPageStep);
                yield return loginPageStep;
            }

            credentialSubmitStep.Status = FlowStepStatus.Failed;
            credentialSubmitStep.CompletedAt = DateTime.UtcNow;
            credentialSubmitStep.Error = RedirectCaptureError(redirectException);
            yield return credentialSubmitStep;
            yield break;
        }

        CompleteCredentialStep(credentialSubmitStep, pageShown.Task.IsCompleted);
        yield return credentialSubmitStep;

        if (pageShown.Task.IsCompleted && credentialSubmitStep.Request is not null)
        {
            loginPageStep.ResponseExplanation += " It was a sign-in page: the form was submitted and the provider sent the browser back.";
            yield return loginPageStep;
        }

        // Step 4: the IdP validates credentials and redirects with the access token in the fragment.
        // The access token is in the URL FRAGMENT (after #), which browsers never send to the
        // server — so it has to be parsed client-side from the captured redirect URL itself,
        // unlike Authorization Code's query-string parameters.
        var fragment = redirectResult.Fragment.TrimStart('#');
        // The standard puts the answer after the '#', but some providers put errors after the '?'.
        var answerInQuery = fragment.Length == 0 && redirectResult.Query.Length > 1;
        var fragmentParams = HttpUtility.ParseQueryString(answerInQuery ? redirectResult.Query.TrimStart('?') : fragment);
        var accessToken = fragmentParams["access_token"];
        var returnedState = fragmentParams["state"];
        var error = fragmentParams["error"];

        var authRedirectStep = new FlowStep
        {
            StepNumber = ++step,
            Title = "Identity provider validates and redirects with the token",
            InYourApp = "The token comes back in the address after '#', where browser history and page scripts can reach it.",
            Explanation = "The server checks the credentials. If valid, it redirects back with the access token attached directly to the URL fragment — no code, no separate exchange step.",
            Status = FlowStepStatus.InProgress,
            StartedAt = DateTime.UtcNow,
            DeprecationWarning =
                "DEPRECATED — removed in OAuth 2.1. The access token below came back as part of the redirect URL " +
                "(after the '#'), not through a server-to-server exchange. That means it can end up in browser " +
                "history, can be read by any script running on the redirect page, and can end up in logging that " +
                "captures full URLs. Authorization Code + PKCE keeps the token out of URLs: it comes back in the " +
                "response body of a direct POST to the token endpoint. There's " +
                "also no client authentication step here at all. Real IdPs now default this off (some, like this " +
                "test server's underlying library, technically still support it — the fact that it needs deliberate " +
                "opt-in per client, as it does here, is itself a sign of where the industry has moved). Use " +
                "Authorization Code + PKCE instead; it covers every case Implicit did.",
            ResponseExplanation = UnreportedStatusNote,
            Response = new HttpResponseDetail
            {
                StatusCode = 302,
                ReasonPhrase = "Found",
                Body = redirectResult.ToString(),
                Parameters = string.IsNullOrEmpty(accessToken)
                    ? []
                    :
                    [
                        Explain("access_token_fragment", accessToken, "access_token"),
                        Explain("token_type", fragmentParams["token_type"] ?? "Bearer"),
                        Explain("expires_in", fragmentParams["expires_in"] ?? string.Empty),
                        Explain("state_echoed", returnedState ?? string.Empty, "state"),
                    ],
            },
        };
        yield return authRedirectStep;

        if (returnedState != state)
        {
            authRedirectStep.Status = FlowStepStatus.Failed;
            authRedirectStep.CompletedAt = DateTime.UtcNow;
            authRedirectStep.Error = new FlowError
            {
                ErrorCode = "state_mismatch",
                RawResponse = redirectResult.Fragment,
                PlainEnglishExplanation = "The 'state' value returned does not match what AevumLux sent.",
                LikelyCauses = ["The redirect belongs to an earlier or different login", "The provider doesn't return state unchanged"],
                ActionableFix = "Don't use the code or token. Run the flow again.",
            };
            yield return authRedirectStep;
            yield break;
        }

        // RFC 9207: a provider that names itself on the redirect must be the one we sent the user to.
        var returnedIssuer = fragmentParams["iss"];
        if (returnedIssuer is not null && discovery.Issuer is not null && returnedIssuer != discovery.Issuer)
        {
            authRedirectStep.Status = FlowStepStatus.Failed;
            authRedirectStep.CompletedAt = DateTime.UtcNow;
            authRedirectStep.Error = new FlowError
            {
                ErrorCode = "issuer_mismatch",
                RawResponse = redirectResult.Fragment,
                PlainEnglishExplanation = $"The redirect came from '{returnedIssuer}', but this login was sent to '{discovery.Issuer}'.",
                LikelyCauses = ["A response from a different provider (a mix-up attack)", "A provider that reports its issuer inconsistently"],
                ActionableFix = "Do not exchange the code or use the token.",
            };
            yield return authRedirectStep;
            yield break;
        }

        if (error is not null)
        {
            authRedirectStep.Status = FlowStepStatus.Failed;
            authRedirectStep.CompletedAt = DateTime.UtcNow;
            var (causes, fix) = ErrorGuidance.For(error);
            authRedirectStep.Error = new FlowError
            {
                ErrorCode = error,
                RawResponse = answerInQuery ? redirectResult.Query : redirectResult.Fragment,
                PlainEnglishExplanation = $"The authorization server returned an error: {fragmentParams["error_description"] ?? error}",
                LikelyCauses = causes,
                ActionableFix = fix,
            };
            yield return authRedirectStep;
            yield break;
        }

        if (string.IsNullOrEmpty(accessToken))
        {
            authRedirectStep.Status = FlowStepStatus.Failed;
            authRedirectStep.CompletedAt = DateTime.UtcNow;
            authRedirectStep.Error = new FlowError
            {
                ErrorCode = "missing_token",
                RawResponse = redirectResult.Fragment,
                PlainEnglishExplanation = "The redirect completed without an access token or an error.",
                LikelyCauses = ["The Implicit flow isn't enabled for this client", "The provider returned its answer somewhere else, such as in the query string"],
                ActionableFix = "Check the client's settings at your provider. Prefer Authorization Code + PKCE.",
            };
            yield return authRedirectStep;
            yield break;
        }

        authRedirectStep.Status = FlowStepStatus.Success;
        authRedirectStep.CompletedAt = DateTime.UtcNow;
        authRedirectStep.ResponseExplanation = UnreportedStatusNote + " The browser was redirected back with the access token sitting in the URL fragment — visible to this step, but also to anything else with access to that URL.";
        yield return authRedirectStep;

        // Step 5: the client's popup notices the redirect and reads the token out of it.
        var captureStep = new FlowStep
        {
            StepNumber = ++step,
            Title = "Client's popup captures the token",
            InYourApp = "What the old app does: reads access_token from the address fragment and checks state.\nTo migrate: request response_type=code with PKCE, and exchange the code, with your code_verifier, at token_endpoint.",
            Explanation = "AevumLux's popup recognizes the navigation to its own redirect_uri, stops the browser from loading it, and reads the access token straight out of the URL fragment. Entirely local — no network call, and no separate exchange step exists in this flow.",
            Status = FlowStepStatus.Success,
            StartedAt = DateTime.UtcNow,
            CompletedAt = DateTime.UtcNow,
            ResponseExplanation = "The popup closes. AevumLux now holds the access token directly.",
        };
        yield return captureStep;
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<FlowStep> SimulateResourceOwnerPasswordAsync(
        OidcProvider provider,
        DiscoveryDocument discovery,
        string username,
        string password,
        string rawClientSecret,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Guard.AgainstNull(provider, nameof(provider));
        Guard.AgainstNull(discovery, nameof(discovery));

        if (string.IsNullOrWhiteSpace(discovery.TokenEndpoint))
            throw new InvalidOperationException("The discovery document has no token_endpoint.");

        var requestStep = new FlowStep
        {
            StepNumber = 1,
            Title = "Client calls the token endpoint with raw credentials",
            InYourApp = "Don't build this. It is here to help you recognise and debug an old app; use Authorization Code + PKCE for new work.\nWhat the old app does: collects the username and password in its own form and POSTs them with grant_type=password, client_id and scope.",
            Explanation = "AevumLux collects the user's username and password itself — in its own UI, not the identity provider's — and posts them directly to the token endpoint.",
            Status = FlowStepStatus.InProgress,
            StartedAt = DateTime.UtcNow,
            DeprecationWarning =
                "DEPRECATED — dropped in OAuth 2.1. Look at the request body: it contains the raw " +
                "'username' and 'password' fields. This app (not the identity provider) is the thing that saw " +
                "the user's actual password, which defeats the entire point of delegated authorization — the " +
                "IdP exists so client apps never need to touch credentials. Concretely, this breaks multi-factor " +
                "authentication and federated/SSO login (there's no place for a second factor or a redirect to " +
                "a corporate IdP in a single password field), and it trains users to type their password into " +
                "any app that asks, which is exactly the muscle memory phishing relies on. Authorization Code + " +
                "PKCE is the replacement: the user authenticates on the identity provider's own page, which the " +
                "client app never sees when it uses the system browser.",
        };
        yield return requestStep;

        var formValues = new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["username"] = username,
            ["password"] = password,
            ["client_id"] = provider.ClientId,
        };

        if (!string.IsNullOrWhiteSpace(rawClientSecret))
            formValues["client_secret"] = rawClientSecret;
        if (!string.IsNullOrWhiteSpace(provider.Scopes))
            formValues["scope"] = provider.Scopes;

        var parameters = new List<ParameterExplanation>
        {
            Explain("grant_type_password", "password", "grant_type"),
            Explain("username_ropc", username, "username"),
            Explain("password_ropc", "••••••••", "password"),
            Explain("client_id", provider.ClientId),
        };
        if (!string.IsNullOrWhiteSpace(rawClientSecret))
            parameters.Add(Explain("client_secret", rawClientSecret));
        if (!string.IsNullOrWhiteSpace(provider.Scopes))
            parameters.Add(Explain("scope", provider.Scopes));

        await ExecuteTokenRequestAsync(requestStep, discovery.TokenEndpoint!, provider, formValues, cancellationToken, parameters);
        var response = requestStep.Response;
        var status = requestStep.Status;
        var error = requestStep.Error;
        var completedAt = requestStep.CompletedAt;

        requestStep.Response = null;
        requestStep.Status = FlowStepStatus.Success;
        requestStep.Error = null;
        requestStep.ResponseExplanation = null;
        yield return requestStep;

        var responseStep = new FlowStep
        {
            // Shown here because the warning renders on the response card, which the request step lacks.
            DeprecationWarning = requestStep.DeprecationWarning,
            StepNumber = 2,
            Title = "Identity provider validates the credentials and issues tokens",
            InYourApp = "To migrate: remove your password form and send users to the provider's login with Authorization Code + PKCE. Multi-factor and single sign-on then work.",
            Explanation = "The server checks the username/password directly (no separate login page was ever shown) and, if valid, issues an access token — same trust boundary violation either way: the IdP has to just take AevumLux's word for what the user actually typed.",
            Status = status,
            StartedAt = completedAt ?? DateTime.UtcNow,
            CompletedAt = completedAt,
            Response = response,
            Error = error,
            ResponseExplanation = status == FlowStepStatus.Success ? "The token endpoint returned a valid token response." : null,
        };
        AnnotateTokenResponseParameters(responseStep.Response);
        yield return responseStep;

        if (status == FlowStepStatus.Success && HasIdToken(response?.Body))
            yield return await ValidateIdTokenAsync(3, "In the old app:", response?.Body, discovery, provider.ClientId, null, cancellationToken);
    }

    private static Uri AddToQuery(Uri url, IReadOnlyList<(string Name, string Value)> extras)
    {
        if (extras.Count == 0)
            return url;

        var uriBuilder = new UriBuilder(url);
        var query = HttpUtility.ParseQueryString(uriBuilder.Query);
        foreach (var (name, value) in extras)
            query[name] = value;
        uriBuilder.Query = query.ToString();
        return uriBuilder.Uri;
    }

    private static ParameterExplanation ExplainExtra((string Name, string Value) extra) => new()
    {
        Name = extra.Name,
        Value = extra.Value,
        Explanation = "Extra parameter you added. The provider defines what it does, so your own app must send it in this request too.",
    };

    private static Uri BuildImplicitAuthorizeUrl(string authorizationEndpoint, OidcProvider provider, string state)
    {
        var uriBuilder = new UriBuilder(authorizationEndpoint);
        var query = HttpUtility.ParseQueryString(uriBuilder.Query);
        query["response_type"] = "token";
        query["client_id"] = provider.ClientId;
        query["redirect_uri"] = provider.RedirectUri;
        query["scope"] = provider.Scopes;
        query["state"] = state;
        uriBuilder.Query = query.ToString();
        return uriBuilder.Uri;
    }

    /// <summary>
    /// When the provider wants the secret in a header, takes it out of the form and returns the
    /// header value (RFC 6749 2.3.1); otherwise returns null and leaves the form alone.
    /// </summary>
    internal static string? TakeBasicAuthorization(OidcProvider provider, Dictionary<string, string> form)
    {
        if (!provider.SecretInHeader || !form.Remove("client_secret", out var secret))
            return null;

        var credentials = $"{Uri.EscapeDataString(provider.ClientId)}:{Uri.EscapeDataString(secret)}";
        return "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials));
    }

    private static void ShowBasicAuthorization(HttpRequestDetail request, string? authorization)
    {
        if (authorization is null)
            return;

        request.Headers["Authorization"] = authorization;
        request.Parameters.RemoveAll(p => p.Name == "client_secret");
        request.Parameters.Add(Explain("authorization_header", authorization, "Authorization header"));
    }

    /// <summary>The start of the browser check, or null when the run did not ask for it.</summary>
    private static BrowserAccessResult? StartBrowserAccess(OidcProvider provider)
    {
        if (!provider.SendAsBrowserApp)
            return null;

        return BrowserAccessRules.OriginOf(provider.RedirectUri) is { } origin
            ? new BrowserAccessResult { Origin = origin }
            : new BrowserAccessResult { NotChecked = $"Browser access was not checked: the redirect URI '{provider.RedirectUri}' is not a web address, so there is no origin to send." };
    }

    /// <summary>
    /// Adds the other two requests a single-page app makes of the provider, the discovery document and
    /// (when there is an access token) UserInfo, to what the token request already found.
    /// </summary>
    private async Task<BrowserAccessResult?> CompleteBrowserAccessAsync(
        BrowserAccessResult? browserAccess, OidcProvider provider, DiscoveryDocument discovery, string? tokenResponseBody, CancellationToken cancellationToken)
    {
        if (browserAccess is null || browserAccess.NotChecked is not null)
            return browserAccess;

        var origin = browserAccess.Origin;
        browserAccess.Checks.InsertRange(0, await _browserProbe.GetAsync("Discovery document", DiscoveryService.BuildDiscoveryUrl(provider.IssuerUrl), origin, null, cancellationToken));

        if (AccessTokenOf(tokenResponseBody) is { } accessToken && !string.IsNullOrWhiteSpace(discovery.UserinfoEndpoint))
            browserAccess.Checks.AddRange(await _browserProbe.GetAsync("UserInfo endpoint", discovery.UserinfoEndpoint, origin, accessToken, cancellationToken));

        return browserAccess;
    }

    private static string? AccessTokenOf(string? tokenResponseBody)
    {
        try
        {
            using var doc = JsonDocument.Parse(tokenResponseBody ?? string.Empty);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? ReadString(doc.RootElement, "access_token") : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task ExecuteTokenRequestAsync(
        FlowStep step,
        string tokenEndpoint,
        OidcProvider provider,
        Dictionary<string, string> formValues,
        CancellationToken cancellationToken,
        List<ParameterExplanation>? parameters = null,
        BrowserAccessResult? browserAccess = null)
    {
        // Set only when the run asked for the browser check and the redirect URI has a web origin.
        var origin = browserAccess?.NotChecked is null ? browserAccess?.Origin : null;
        var tokenExtras = ExtraParameters.Parse(provider.TokenParameters);
        foreach (var (name, value) in tokenExtras)
            formValues[name] = value;
        var authorization = TakeBasicAuthorization(provider, formValues);
        step.Request = new HttpRequestDetail
        {
            Method = "POST",
            Url = tokenEndpoint,
            Headers = new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded" },
            Body = string.Join("&", formValues.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}")),
            Parameters = [.. parameters ?? [], .. tokenExtras.Select(ExplainExtra)],
        };
        ShowBasicAuthorization(step.Request, authorization);
        if (origin is not null)
            step.Request.Headers["Origin"] = origin;

        try
        {
            // A form post with no Authorization header needs no preflight; with one, the browser asks first.
            if (origin is not null && authorization is not null)
                browserAccess!.Checks.Add(await _browserProbe.PreflightAsync("Token endpoint: preflight", tokenEndpoint, "POST", ["authorization"], origin, cancellationToken));

            using var content = new FormUrlEncodedContent(formValues);
            using var request = new HttpRequestMessage(HttpMethod.Post, tokenEndpoint) { Content = content };
            if (authorization is not null)
                request.Headers.TryAddWithoutValidation("Authorization", authorization);
            if (origin is not null)
                request.Headers.TryAddWithoutValidation("Origin", origin);
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (origin is not null)
                browserAccess!.Checks.Add(BrowserAccessRules.CheckAnswer("Token endpoint", origin, response));

            var rawBody = await response.Content.ReadAsStringAsync(cancellationToken);

            step.Response = new HttpResponseDetail
            {
                StatusCode = (int)response.StatusCode,
                ReasonPhrase = response.ReasonPhrase ?? string.Empty,
                Body = rawBody,
            };
            step.CompletedAt = DateTime.UtcNow;

            if (response.IsSuccessStatusCode)
            {
                step.Status = FlowStepStatus.Success;
                step.ResponseExplanation = "The token endpoint returned a valid token response.";
            }
            else
            {
                step.Status = FlowStepStatus.Failed;
                step.Error = ParseOAuthError(rawBody, formValues.GetValueOrDefault("grant_type"));
            }
        }
        catch (HttpRequestException ex)
        {
            step.Status = FlowStepStatus.Failed;
            step.CompletedAt = DateTime.UtcNow;
            step.Error = new FlowError
            {
                ErrorCode = "connection_failed",
                RawResponse = ex.Message,
                PlainEnglishExplanation = $"Could not reach the token endpoint: {ex.Message}",
                LikelyCauses = ["The provider isn't running, or this PC can't reach it", "The address in the discovery document is wrong", "The server's TLS certificate isn't trusted by this PC"],
                ActionableFix = "Check the Issuer URL and your network. For the bundled test IdP, check that it is running.",
            };
        }
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static FlowError InvalidDeviceResponse(string rawBody) => new()
    {
        ErrorCode = "invalid_device_response",
        RawResponse = rawBody,
        PlainEnglishExplanation = "The provider answered, but not with a usable device authorization response: device_code, user_code and verification_uri are required.",
        LikelyCauses = ["The URL is not the provider's device authorization endpoint", "The provider names or nests these fields differently from RFC 8628"],
        ActionableFix = "Compare the response body below with the provider's documentation.",
    };

    private static FlowError ParseOAuthError(string rawBody, string? grantType = null)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawBody);
            var root = doc.RootElement;
            // Gateways and rate limiters answer with JSON of their own, where "error" may be anything.
            var errorCode = root.ValueKind == JsonValueKind.Object ? ReadString(root, "error") : null;
            var description = root.ValueKind == JsonValueKind.Object ? ReadString(root, "error_description") ?? string.Empty : string.Empty;
            if (errorCode is null)
            {
                return new FlowError
                {
                    ErrorCode = "unknown_error",
                    RawResponse = rawBody,
                    PlainEnglishExplanation = "The server returned an error that isn't in the OAuth format.",
                    LikelyCauses = ["Too many requests", "A gateway or firewall answered in the provider's place"],
                    ActionableFix = "Check the status code and the raw response body.",
                };
            }

            var (causes, fix) = ErrorGuidance.For(errorCode, grantType);
            return new FlowError
            {
                ErrorCode = errorCode,
                RawResponse = rawBody,
                PlainEnglishExplanation = string.IsNullOrEmpty(description) ? $"The server rejected the request: {errorCode}" : description,
                LikelyCauses = causes,
                ActionableFix = fix,
            };
        }
        catch (JsonException)
        {
            return new FlowError
            {
                ErrorCode = "unparseable_error",
                RawResponse = rawBody,
                PlainEnglishExplanation = "The server returned an error response that wasn't valid JSON.",
                LikelyCauses = ["The URL isn't the provider's OAuth endpoint", "A proxy or gateway answered with a page of its own"],
                ActionableFix = "Check the status code, the URL and the raw response body.",
            };
        }
    }

    private static Uri BuildAuthorizeUrl(string authorizationEndpoint, OidcProvider provider, string state, string codeChallenge, string? nonce)
    {
        var uriBuilder = new UriBuilder(authorizationEndpoint);
        var query = HttpUtility.ParseQueryString(uriBuilder.Query);
        query["response_type"] = "code";
        query["client_id"] = provider.ClientId;
        query["redirect_uri"] = provider.RedirectUri;
        query["scope"] = provider.Scopes;
        query["state"] = state;
        query["code_challenge"] = codeChallenge;
        query["code_challenge_method"] = "S256";
        if (nonce is not null)
            query["nonce"] = nonce;
        uriBuilder.Query = query.ToString();
        return uriBuilder.Uri;
    }

    private static (string Verifier, string Challenge) GeneratePkcePair()
    {
        var verifier = GenerateRandomUrlSafeString(64);
        var challengeBytes = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        var challenge = Base64UrlEncode(challengeBytes);
        return (verifier, challenge);
    }

    private static string GenerateRandomUrlSafeString(int byteLength)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteLength);
        return Base64UrlEncode(bytes);
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
