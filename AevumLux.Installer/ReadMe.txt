AevumLux
========

A Windows desktop tool for understanding and debugging OAuth 2.0 / OpenID
Connect. It's a learning/portfolio project.

JWT Decoder, Token Validator, Token Actions and Token Diff work against any
standards-compliant provider you point them at. Flow Simulator has been run
against the bundled test identity server (installed alongside this app, in
the TestIdp\ folder). It can send the extra parameters real providers ask
for, but sign-ins against them have not been tried.


Trying Flow Simulator
----------------------

Flow Simulator needs a running OAuth/OIDC server to actually call. This
install includes one for exactly that purpose.

- Open the app and go to Settings. With "Show flow explanations" on (the default),
  it has a Test Identity Provider section with a status indicator,
  Start/Stop buttons, the local URL it's running on, and a live console log.
- Click Start, then go to Flow Simulator, pick one of the seeded scenario
  providers from the dropdown (this selects its flow), and press Run.
- If you try to run a scenario while the test IdP is stopped, Flow Simulator
  shows an inline prompt to start it, instead of a raw connection error.

See Scenarios.md (included alongside this file — opens fine in Notepad) for
the client secrets and test credentials each seeded scenario expects, and
what result to expect from each one.


What each flow demonstrates
----------------------------

- Client Credentials — machine-to-machine auth, no user involved.
- Authorization Code + PKCE — the flow used when a real person signs in
  through a browser. The current recommended flow for apps with a login
  screen.
- Refresh Token — exchanging a long-lived refresh token for a new access
  token without involving the user again.
- Device Code — signing in on a device with no easy way to type a password
  (a CLI, a smart TV) by entering a short code on a second device.
- Implicit (deprecated) — included to show, with a real token, exactly why
  the OAuth 2.1 draft drops this flow.
- ROPC (deprecated) — included to show why collecting a user's raw password
  directly in a client app defeats the point of delegated authorization.


Your data
----------

Settings and local data live in:
  %LOCALAPPDATA%\AevumLux\

Uninstalling AevumLux leaves this folder alone, so your settings survive a
reinstall or upgrade. To remove it, use "Delete my data and close" in the
app's Settings before uninstalling, or delete the folder by hand.


License
--------

MIT License. See License.rtf, included with this installer.
