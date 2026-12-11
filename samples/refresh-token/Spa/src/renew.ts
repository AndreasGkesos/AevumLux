// oidc-client-ts renews the access token by itself, using the refresh token, shortly before it
// expires. This only reports what happens, and handles the case where renewing fails.
import { auth, signIn } from "./auth";

const out = document.querySelector("#out")!;

auth.events.addUserLoaded((user) => {
  out.textContent = `Token renewed at ${new Date().toLocaleTimeString()}, valid for ${user.expires_in} seconds`;
});

auth.events.addSilentRenewError((error) => {
  // invalid_grant: expired, revoked or already used. The user has to sign in again.
  out.textContent = `Could not renew: ${error.message}`;
  void auth.removeUser().then(signIn);
});
