# Protect your API: build it yourself

The code from the "Protect your API" guide on the Concepts & Guides page, as runnable projects: an API that checks
the access tokens it receives (scopes, roles, a check per object, a middleware), and a program that
calls it. Test users: `alice` / `alice-password` (an administrator) and `bob` / `bob-password`.

| Folder | What it is | Run | Address |
|---|---|---|---|
| `IdentityServer` | Issues the tokens, built on OpenIddict | `dotnet run` | http://localhost:5200 |
| `Api` | The orders API: controllers, policies, middleware | `dotnet run` | http://localhost:5100 |
| `Client` | Two programs that call the API as themselves | `dotnet run` (after the other two) | none |

Tokens: a person signs in through client `my-app` (authorization code; use Flow Simulator, redirect URI
`http://localhost:7890/callback`). The programs use client credentials: `reporting-job` (may read) and
`my-service` (may read and write), each with the secret `<client id>-secret`.

What the server protects, and who may ask for what (`IdentityServer/Seed.cs`):

| API (becomes `aud`) | Scopes | `my-app` | `reporting-job` | `my-service` |
|---|---|---|---|---|
| `orders-api` (the one built here) | `orders.read`, `orders.write` | both | `orders.read` | both |
| `billing-api` (not built) | `billing.read` | no | no | yes |

A token for `billing.read` is genuine but has `aud` `billing-api`, so the orders API refuses it with 401.
The Client project shows it.

What each caller may do:

| Caller | List own orders | Read someone else's | Create | Delete | List all |
|---|---|---|---|---|---|
| alice (admin) | yes | yes | yes | yes | yes |
| bob | yes | 404 | yes | 403 | 403 |
| my-service | yes | 404 | yes | 403 | 403 |
| reporting-job | yes | 404 | 403 | 403 | 403 |
| no token | 401 | 401 | 401 | 401 | 401 |

The "write" columns assume the token asked for `orders.write`: without the scope, even alice gets 403.
