// A single-page app: a public client, so there is no client secret anywhere.
import { InMemoryWebStorage, UserManager, WebStorageStateStore } from "oidc-client-ts";

export const auth = new UserManager({
  authority: "http://localhost:5200", // your provider's issuer URL
  client_id: "my-app",
  redirect_uri: "http://localhost:7890/callback", // must match the registered one
  // Where the provider sends the browser after signing out. Must be registered too.
  post_logout_redirect_uri: "http://localhost:7890/",
  response_type: "code", // PKCE is added automatically
  scope: "openid profile email",
  // Tokens stay in memory, so a page reload signs in again. The library's default,
  // sessionStorage, survives reloads but any script on the page can read it.
  userStore: new WebStorageStateStore({ store: new InMemoryWebStorage() }),
});

export function signIn(): Promise<void> {
  return auth.signinRedirect();
}

// "Create account" asks the provider to start on its sign-up page. screen_hint is not part of the
// standard; providers such as Auth0 use it, and one that doesn't know it ignores it.
export function signUp(): Promise<void> {
  return auth.signinRedirect({ extraQueryParams: { screen_hint: "signup" } });
}

// Run this on the redirect URI. It checks state, exchanges the code with the code_verifier
// and removes what was saved. It throws if the provider sent an error.
export async function completeSignIn() {
  const user = await auth.signinRedirectCallback();
  // Take the code out of the address bar and the history.
  window.history.replaceState({}, "", "/");
  return user;
}

// Sends the browser to the provider's sign-out address with the ID token as id_token_hint, which tells
// it which session to end. It then comes back to post_logout_redirect_uri.
export function signOut(): Promise<void> {
  return auth.signoutRedirect();
}
