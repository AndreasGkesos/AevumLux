import { auth } from "./auth";

export async function getOrders(): Promise<unknown> {
  const user = await auth.getUser();
  if (!user || user.expired) {
    await auth.signinRedirect();
    return;
  }

  const response = await fetch("http://localhost:5100/orders", {
    headers: { Authorization: `Bearer ${user.access_token}` },
  });

  // 401: the token is missing, expired or not meant for this API. 403: it lacks a permission.
  if (!response.ok) throw new Error(`API answered ${response.status}`);
  return response.json();
}
