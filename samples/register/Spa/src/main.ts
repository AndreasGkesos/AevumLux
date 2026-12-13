import { completeSignIn, signIn, signOut, signUp } from "./auth";

const out = document.querySelector("#out")!;
const show = (value: unknown) => (out.textContent = String(value));

if (window.location.pathname === "/callback") {
  completeSignIn()
    // user.profile holds the claims of the ID token. sub identifies the user.
    .then((user) => show(`Signed in as ${user.profile.name} (${user.profile.email}, sub ${user.profile.sub})`))
    .catch((error) => show(`Sign-in failed: ${error.message}`));
} else {
  show("Not signed in.");
}

document.querySelector("#signup")!.addEventListener("click", () => void signUp());
document.querySelector("#login")!.addEventListener("click", () => void signIn());
document.querySelector("#logout")!.addEventListener("click", () => void signOut().catch((error) => show(error.message)));
