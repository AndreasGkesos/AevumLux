// A background service that calls an API as itself. Run: npx tsx worker.ts
// Server-side only: a browser app must never hold a client secret.

const tokenEndpoint = "http://localhost:5200/connect/token"; // from the discovery document
const clientId = "my-worker";
// A secret belongs in an environment variable or a secret store, never in source control.
const clientSecret = process.env.WORKER_SECRET ?? "my-worker-secret";

let cached: { token: string; expiresAt: number } | undefined;

// Reuse the token until shortly before it expires. Don't ask for a new one on every call.
async function getToken(): Promise<string> {
  if (cached && Date.now() < cached.expiresAt - 60_000) return cached.token;

  const response = await fetch(tokenEndpoint, {
    method: "POST",
    body: new URLSearchParams({
      grant_type: "client_credentials",
      client_id: clientId,
      client_secret: clientSecret,
      scope: "api",
    }),
  });
  if (!response.ok) throw new Error(`Token request failed: ${await response.text()}`);

  const body = (await response.json()) as { access_token: string; expires_in: number };
  cached = { token: body.access_token, expiresAt: Date.now() + body.expires_in * 1000 };
  console.log(`Got a new token, valid for ${body.expires_in} seconds`);
  return cached.token;
}

async function callApi(): Promise<Response> {
  return fetch("http://localhost:5100/orders", {
    headers: { Authorization: `Bearer ${await getToken()}` },
  });
}

async function main() {
  for (let run = 1; run <= 3; run++) {
    let response = await callApi();

    // The API may refuse a token early, for example after the provider changed its keys: try once more.
    if (response.status === 401) {
      cached = undefined;
      response = await callApi();
    }

    console.log(`Run ${run}: API answered ${response.status}: ${await response.text()}`);
    await new Promise((resolve) => setTimeout(resolve, 1000));
  }
}

main();
