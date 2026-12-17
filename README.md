# AevumLux

A Windows desktop app I built to actually understand OpenID Connect and OAuth 2.0 — not just read about them. It's a learning/portfolio project. The aim is that you can rehearse a login or API integration against your own or a hosted identity provider before writing it, and come away knowing the steps and inputs your app needs.

**How far that is tested:** the flows have been run against the self-hosted test identity server in this repo. Support for real providers (extra request parameters, Google's and Microsoft Entra's differences) follows their documentation, but sign-ins against them have not been tried.

---

## Screenshots

**Flow Simulator** runs a real flow against a provider, step by step, with each request and response and a note on what your own app has to do:

![Flow Simulator running Authorization Code + PKCE](docs/images/flow-simulator.png)

**Browser access (CORS)** reports whether a browser would let a single-page app read the provider's answers. Here the origin isn't allowed, so every check fails, and the panel says what a browser would do:

![Browser access panel with three failed checks](docs/images/browser-access.png)

**Flow Guides** teach each flow with a diagram, what you should see at each step, and the code to build it:

![Authorization Code + PKCE guide with its diagram](docs/images/flow-guide.png)

---

## Features

Navigation is organised into tiers, roughly by how central each page is to real debugging work: core debugging tools first, informational/comparison tools second. Flow Simulator is always available; a Settings toggle controls whether it shows scenario picker/teaching text (and whether the Flow Guides and Concepts & Guides pages appear in navigation at all) or stays a clean, minimal debugging tool.

| Feature | Description |
|---|---|
| Discovery Explorer | Fetch and browse `.well-known/openid-configuration`, with a warning when the issuer doesn't match |
| JWT Decoder | One paste, three tabs: header and payload with expiry; claims grouped and explained, with security observations; what each scope grants. The signature is not verified here |
| Token Validator | Signature (RSA and ECDSA), expiry, issuer and audience, each reported on its own, including "not checked". A second tab shows the provider's signing keys and raw JWKS, highlighting the key that signed the token |
| Token Actions | Ask the provider about a token: UserInfo, introspection and revocation, with the request, response and what your own app should do |
| Token Diff | Side-by-side diff of two tokens' claims |
| Flow Simulator | Authorization Code + PKCE (public or confidential), Client Credentials, Device Code, Refresh Token, and the deprecated Implicit and Password flows, shown request by request with an "In your app" note for each step and a copyable `curl.exe` command, and a tile for every token a run returns (access, ID and refresh). ID tokens are validated, a provider's refusal is shown in its own words, steps that couldn't be observed in the sign-in window say so, and for a single-page app, a check of what its browser would let it read (see below) |
| Providers | Save a provider's issuer, JWKS URI, client ID, redirect URI, scope and extra parameters. Client secrets are never saved |
| Session History | What you typed and what you got back; cleared on close |
| Flow Guides | Which flow to use, then a guide per flow for building it yourself: identity server, API and client in C# or TypeScript, with a diagram of the flow, what you should see at each step and what to check when it fails. Implicit and Password explain how to move away |
| Concepts & Guides | What is not a flow but every real app needs. Terms: the words the guides use and where each is set up. Scopes, APIs and clients: how they fit together, with a worked example of two APIs. Sign-up and sign-out: creating an account with the best practices (hashed passwords, long-not-complex rules, email confirmation, the same answer for known and unknown addresses, rate limits) and ending both the app's and the server's session. Protect your API: a JwtBearer setup with scope, role and per-object checks, a middleware and a client that calls the API |
| Settings | Choose a light, dark or Windows theme, show or hide the guides and flow explanations (on by default), run the bundled test identity server, open the log folder, set the log level, delete your data and see the app's version |

### Provider-specific parameters

Providers accept or require parameters of their own, such as Auth0's `audience` or Google's `access_type=offline`. Flow Simulator's **Extra parameters** tab sends them with the `/authorize` (or device authorization) request, the `/token` request, or both.

### Browser access (CORS) for single-page apps

A single-page app calls the provider from the browser, which refuses to give the page an answer from another origin unless the server allows that origin (CORS). Postman and curl never refuse, so a rehearsal can work here and fail in the browser.

Tick **Check browser access (CORS)** in Flow Simulator (or save the provider as a single-page app in Providers) for Authorization Code + PKCE or Refresh Token. The requests are then sent with the `Origin` a browser would add, taken from the redirect URI, and the token response step shows whether a browser would let the page read each answer:

- the discovery document,
- the token endpoint (and its preflight, if the request carries an `Authorization` header),
- UserInfo, which always needs a preflight because of the bearer token.

The report follows the browser's rules: an exact origin match (or `*`), one value only, a 2xx answer to the preflight, and `authorization` named in `Access-Control-Allow-Headers` (a `*` does not cover it). The token request is still sent when its check fails, so the rest of the flow shows. A failed UserInfo preflight is reported and the UserInfo request itself is not sent, as a browser would not send it. The test scenarios `ac-spa` (allowed) and `ac-spa-no-cors` (not allowed) show both outcomes.

It is a report, not a browser: it covers these three requests, not the signing keys (JWKS) or your own API, which has its own CORS setting, and it can't say whether a provider such as Microsoft Entra accepts a single-page registration here.

---

## Session History

Session History is a debugging scratchpad: for each action it keeps **what you typed and what came back**, including failed attempts.

| Action | Typed | Got back |
|---|---|---|
| JWT decode | the token | header and payload, or the error |
| Discovery fetch | issuer URL | the discovery document, or the error |
| Token validation | token, JWKS URI, expected issuer and audience | the verdict and each check, or the error |
| Token action | token, issuer, client ID and secret | the request and the provider's response |
| Flow run | the fields the flow uses, including client secret, username, password and refresh token | each step's request and response, including issued tokens |

**Nothing is masked.** Entries contain real secrets and tokens, so check before you copy one into a ticket or share your screen. History lives in memory only (up to 200 entries), is never written to disk or to the log files, and is gone when you close the app. Token Diff and the signing keys tab don't record entries.

## Build it yourself

The code the guides show is in [`samples/`](samples), as projects that run: an OpenIddict identity server, an API and clients, an identity server with a sign-up page for sign-up and sign-out, and an orders API with a client for protecting an API. They need the **.NET 10 SDK**, and Node.js 22 or later for the TypeScript versions. They are outside `AevumLux.sln`, and use ports 5200 (server), 5100 (API) and 7890 (app).

## Work in progress

Known issues, most important first:

- **Introspection guidance is incomplete.** An `active` token still needs its audience and scope checked.
- **No summary of the steps.** The "In your app" notes are spread over the step cards, with no single copy that uses your values.
- **Some provider errors only show in the sign-in window:** an error page sent with status 200, reached through a redirect, or shown after the login form is submitted.

Planned, not started:

- **System browser sign-in** (next): Flow Simulator will be able to open your real browser and receive the redirect on a local address, instead of the embedded window. That makes it work with providers that refuse embedded browsers (Google), and uses your existing sessions and passkeys.
- A sign-out flow in Flow Simulator, and calling your own API with a token.

---

## Known limitations

- **Sign-in happens in an embedded browser.** Some providers restrict that (Google may refuse it). A real desktop or mobile app should use the system browser.
- **The browser check reports, it doesn't enforce.** AevumLux isn't a browser: it sends the `Origin` and judges the answers. It doesn't cover the JWKS endpoint or your own API, and it has not been tried against a hosted provider.
- **Microsoft Entra single-page registrations can't be used here.** Entra only redeems their codes from a browser origin. Register the redirect URI as a desktop or web platform to test.
- **Client authentication is by client secret only** (no `private_key_jwt` or mutual TLS).
- **The installer always adds a desktop shortcut**, including on upgrades, unless installed with `msiexec ... INSTALLDESKTOPSHORTCUT=0`.
- **Values are copied between pages by hand.** That is deliberate for a debugging tool.

---

## Tech Stack

| Layer | Technology |
|---|---|
| UI Framework | WinUI 3 with Windows App SDK |
| Language | C# on .NET 10 |
| MVVM | CommunityToolkit.Mvvm (source generators) |
| OIDC and OAuth requests | Written by hand over `HttpClient`, so every request can be shown |
| JWT | System.IdentityModel.Tokens.Jwt |
| HTTP | Microsoft.Extensions.Http |
| Local Storage | LiteDB |
| Browser Redirect | WebView2 |
| Design | Fluent UI, Mica background, Windows 11 design language |

---

## Architecture

Five projects, four of them in one solution (the installer is separate, see below):

- **AevumLux** — the WinUI 3 desktop app. Strict MVVM: Views are XAML only, all logic lives in ViewModels.
- **AevumLux.Core** — class library with zero UI dependency. All business logic, services, models and repositories live here, injected through interfaces via `Microsoft.Extensions.DependencyInjection`.
- **AevumLux.TestIdentityServer** — a small, self-hosted OpenIddict-based OAuth/OIDC server used to drive Flow Simulator's live testing. Runs standalone; see its own `SETUP.md`/`SCENARIOS.md`. It has no user of its own: each scenario file names the person its client signs in (`testUsername`, `testPassword`, `testUserId`, and optionally `testName` and `testEmail`), and the tokens say what that file says, with the name and email only when `profile` and `email` are asked for.
- **AevumLux.Tests** — xUnit tests: unit tests for the Core logic (token validation, the token and number helpers), and integration tests that start the bundled test server on a free port, check its scenarios over HTTP, and run the Flow Simulator against it with a headless browser (over 200 tests in all). No UI tests.
- **AevumLux.Installer** — a WiX Toolset project that packages AevumLux and the published TestIdentityServer into one self-contained MSI installer. Lives outside the `.sln` (a different toolchain, not something you build/debug day to day) — see "Building the installer" below.

App data (`aevumlux.db`, `settings.json`, and the sign-in window's `WebView2` folder) lives at `%LOCALAPPDATA%\AevumLux\` — the app is unpackaged, so no MSIX/`ApplicationData` persistence is used.

Logs (`aevumlux-{date}.log`) live at `%LOCALAPPDATA%\AevumLux\Logs\` — daily rolling, 30-day retention, 10MB per-file size cap. Every unhandled exception, plus an audit trail of meaningful user actions across every feature, is logged there via Serilog through the standard `ILogger<T>` pattern. Open the folder directly from Settings, or adjust the minimum log level (Debug/Information/Warning) live without restarting.

---

## Getting Started

### Install

Windows 10 version 1809 or later, 64-bit. Download the latest `AevumLux-<version>.msi` from the [Releases](https://github.com/AndreasGkesos/AevumLux/releases) page and run it. There is nothing else to install: .NET, the Windows App Runtime and the bundled test identity server are in the package. The installer is not code-signed, so Windows SmartScreen may warn before it runs. Installing a newer version over an older one upgrades it.

### Prerequisites (to build it yourself)

- Windows 10 version 1809 or later (Windows 11 recommended)
- Visual Studio 2026 with the **Windows application development** workload
- .NET 10 SDK
- Windows App SDK 2.7 (installed by NuGet)

### Build and run

```
git clone https://github.com/AndreasGkesos/AevumLux.git
cd AevumLux
# Open AevumLux.sln in Visual Studio 2026
# Set AevumLux as the startup project
# Build and run (x64 recommended)
```

Discovery Explorer, JWT Decoder, Token Validator, Token Actions and Token Diff work against any standards-compliant provider without further setup.

To run the tests: `dotnet test AevumLux.Tests` (about 30 seconds; the integration tests start the bundled test server themselves and never use port 7087, so the app can stay open).

### Trying Flow Simulator

Flow Simulator needs a running OAuth/OIDC server to actually call. This repo includes one for exactly that — `AevumLux.TestIdentityServer`, a small self-hosted OpenIddict-based server with twenty pre-seeded test scenarios (happy paths, common mistakes, a provider error page, an ID token that must be rejected, a user who cancels, Entra-style `scp` and `roles` claims, a narrower scope than asked for, a single-page app with and without CORS, and expired codes and tokens). Picking one selects its flow; client secrets and test users are listed in `SCENARIOS.md`. The main app manages it for you:

- Each scenario client behaves like a separate provider: it can ask only for the scopes registered for it, and anything else is refused. `AevumLux.TestIdentityServer/SCENARIOS.md` lists them.
- On first run, AevumLux automatically publishes `AevumLux.TestIdentityServer` as a self-contained executable into a `TestIdp\` folder next to its own `.exe` — no manual `dotnet run`, no second terminal.
- In **Settings**, with **Show guides and flow explanations** on (the default), there is a **Test Identity Provider** section — a status indicator, Start/Stop buttons, the local URL it's running on, and a live console log.
- If you try to run a Flow Simulator scenario against the local test IdP while it's stopped, you'll get an inline prompt to start it instead of a raw connection error.
- If you change `AevumLux.TestIdentityServer`'s code, run `republish-testidp.bat` in the repo root to overwrite the published copy the app is using — the app only auto-publishes when the executable there is missing, so it won't pick up code changes on its own after the first run. Stop the test server first: the script empties the folder before publishing, so files from an older version can't be left mixed in.

`AevumLux.TestIdentityServer` itself remains fully independent — it can still be built and run on its own from Visual Studio or `dotnet run`, with no dependency on the main app. See `AevumLux.TestIdentityServer/SETUP.md` for setup details and `SCENARIOS.md` for what each seeded scenario demonstrates.

### Building the installer

For a standalone install with no .NET SDK or Visual Studio required on the target machine, run:

```
build-installer.bat
```

from the repo root. This publishes both `AevumLux` and `AevumLux.TestIdentityServer` as self-contained win-x64 executables, copies in the Visual C++ runtime from your Visual Studio installation, then packages them into `AevumLux.Installer\bin\Release\AevumLux.Installer.msi`. The resulting MSI is fully self-contained (embeds its payload, including .NET, the Windows App Runtime and the Visual C++ runtime) and can be copied/run anywhere.

The installer places `AevumLux.exe` and a bundled, pre-published `TestIdp\` folder side by side in `Program Files\AevumLux\<version>\` (each version gets its own folder, so an upgrade cannot lose files) — the same relative layout as a dev build, so the running app finds the test IdP identically either way. It also copies `ReadMe.txt` and `Scenarios.md` alongside the installed exe, since an installed-only user has no repo to read those from.

Run it again after changing app or test-server code to cut a new installer build. `AevumLux/AevumLux.csproj`'s `<Version>` is the single source of truth — bump it before a real release and `build-installer.bat` reads it automatically, passing it into `Product.wxs` as a preprocessor variable, so both the app's assembly version and the MSI's package version always match with no separate edit. Installing a newer version over an older one on the same machine upgrades it (the old version's folder is removed, user data untouched); running an older MSI over a newer install is blocked with a clear message instead of silently downgrading. Uninstalling also leaves your data, which **Settings → Delete my data** removes.

---

## License

MIT ([LICENSE](LICENSE)). The components the installer bundles are listed with their licenses in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
