// A single-page app: a public client, so there is no client secret anywhere.
import { InMemoryWebStorage, UserManager, WebStorageStateStore } from "oidc-client-ts";

export const auth = new UserManager({
  authority: "http://localhost:5200", // your provider's issuer URL
  client_id: "my-app",
  redirect_uri: "http://localhost:7890/callback", // must match the registered one
  response_type: "code", // PKCE is added automatically
  scope: "openid profile offline_access api",
  // Tokens stay in memory, so a page reload signs in again. The library's default,
  // sessionStorage, survives reloads but any script on the page can read it.
  userStore: new WebStorageStateStore({ store: new InMemoryWebStorage() }),
});

// Creates state and the code_verifier, saves them, and leaves for /authorize.
export function signIn(): Promise<void> {
  return auth.signinRedirect();
}

// Run this on the redirect URI. It checks state, exchanges the code with the code_verifier
// and removes what was saved. It throws if the provider sent an error.
export async function completeSignIn() {
  const user = await auth.signinRedirectCallback();
  // Take the code out of the address bar and the history.
  window.history.replaceState({}, "", "/");
  return user;
}
