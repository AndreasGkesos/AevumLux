import { getOrders } from "./api";
import { completeSignIn, signIn } from "./auth";

const out = document.querySelector("#out")!;
const show = (value: unknown) => (out.textContent = String(value));

if (window.location.pathname === "/callback") {
  completeSignIn()
    // user.profile holds the claims of the ID token. sub identifies the user.
    .then((user) => show(`Signed in as ${user.profile.name} (${user.profile.sub})`))
    .catch((error) => show(`Sign-in failed: ${error.message}`));
}

document.querySelector("#login")!.addEventListener("click", () => void signIn());
document.querySelector("#orders")!.addEventListener("click", () =>
  getOrders()
    .then((orders) => show(JSON.stringify(orders)))
    .catch((error) => show(error.message)),
);
