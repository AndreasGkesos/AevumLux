# Authorization Code + PKCE: build it yourself

The code from the Authorization Code + PKCE guide on the Flow Guides page, as runnable projects. Test users: `alice` /
`alice-password` and `bob` / `bob-password`.

| Folder | What it is | Run | Address |
|---|---|---|---|
| `IdentityServer` | The provider, built on OpenIddict | `dotnet run` | http://localhost:5200 |
| `Api` | The API that receives the access token | `dotnet run` | http://localhost:5100 |
| `WebApp` | Client: a server web app | `dotnet run` | http://localhost:7890 |
| `Spa` | Client: a single-page app | `npm install`, `npm run dev` | http://localhost:7890 |

`WebApp` and `Spa` use the same redirect URI, so run one at a time.
