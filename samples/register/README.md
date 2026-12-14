# Sign-up and sign-out: build it yourself

The code from the "Sign-up and sign-out" guide on the Concepts & Guides page, as runnable projects. People create
their own account (confirmed by email), sign in with Authorization Code + PKCE, and sign out.

| Folder | What it is | Run | Address |
|---|---|---|---|
| `IdentityServer` | The provider, built on OpenIddict, with the sign-up page | `dotnet run` | http://localhost:5200 |
| `WebApp` | Client: a server web app | `dotnet run` | http://localhost:7890 |
| `Spa` | Client: a single-page app | `npm install`, `npm run dev` | http://localhost:7890 |

`WebApp` and `Spa` use the same address, so run one at a time. There are no test users: press
"Create account". The confirmation email is not sent anywhere. Open http://localhost:5200/dev/outbox
(or read the terminal of the identity server) and open the link in it.

What the example does, and what it leaves out on purpose:

- Passwords are stored only as salted hashes, and checked in the same time whether or not the account exists.
- The new password must be long (12+ characters) and not an obvious one. There are no rules about
  capitals and symbols.
- Creating an account answers the same whether or not the email is already used. The owner of an
  address learns the difference by email.
- An account can't sign in before its email is confirmed.
- Sign-up and sign-in are limited to 10 attempts a minute per IP address. A real server would also count per account, so one account cannot be attacked from many addresses.
- Not included, but needed for real use: a password reset, a lockout or captcha after repeated
  failures, a check of the password against a list of leaked ones, HTTPS, a database, and a real email service.
