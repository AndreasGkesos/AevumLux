// A command-line tool that signs a person in through another device. Run: npx tsx device.ts

const provider = "http://localhost:5200";
const clientId = "my-device";

async function post(url: string, form: Record<string, string>) {
  const response = await fetch(url, { method: "POST", body: new URLSearchParams(form) });
  return { ok: response.ok, body: (await response.json()) as any };
}

async function main() {
  // The endpoints come from the discovery document.
  const discovery = (await (await fetch(`${provider}/.well-known/openid-configuration`)).json()) as any;

  // 1. Ask for a code.
  const device = await post(discovery.device_authorization_endpoint, {
    client_id: clientId,
    scope: "openid profile offline_access api",
  });
  if (!device.ok) throw new Error(`Could not start: ${JSON.stringify(device.body)}`);

  // 2. Tell the person where to go and what to type.
  console.log(`Open ${device.body.verification_uri}`);
  console.log(`and enter the code ${device.body.user_code}`);

  // 3. Poll until they have done it, no faster than the server asks.
  let interval: number = device.body.interval ?? 5;
  const deadline = Date.now() + device.body.expires_in * 1000;

  for (;;) {
    await new Promise((resolve) => setTimeout(resolve, interval * 1000));
    if (Date.now() > deadline) throw new Error("The code expired. Run again.");

    const poll = await post(discovery.token_endpoint, {
      grant_type: "urn:ietf:params:oauth:grant-type:device_code",
      device_code: device.body.device_code,
      client_id: clientId,
    });

    if (poll.ok) {
      // 4. Use the access token. Keep the refresh token somewhere only this user can read.
      const api = await fetch("http://localhost:5100/orders", {
        headers: { Authorization: `Bearer ${poll.body.access_token}` },
      });
      console.log(`API answered ${api.status}: ${await api.text()}`);
      return;
    }

    if (poll.body.error === "slow_down") interval += 5; // polling too fast
    else if (poll.body.error !== "authorization_pending")
      throw new Error(`Sign-in failed: ${poll.body.error}`); // access_denied, expired_token
  }
}

main().catch((error) => {
  console.error(error.message);
  process.exitCode = 1;
});
