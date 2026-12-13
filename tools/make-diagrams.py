"""Draws the sequence diagrams shown at the top of each guide (AevumLux/Assets/Diagrams/*.png).

Run from the repository root: python tools/make-diagrams.py   (needs Pillow and the Segoe UI fonts)
Solid arrows are requests, dashed arrows are answers, blue arrows travel through the user's browser.
They are pictures, not SVG, because the app's SVG support has no text.
"""
import os
from PIL import Image, ImageDraw, ImageFont

OUT = os.path.join("AevumLux", "Assets", "Diagrams")
S = 2                      # drawn at twice the size so it stays sharp on high-DPI screens
W = 1000
PAD = 20
LINE = 20

FONTS = r"C:\Windows\Fonts"
def font(name, size): return ImageFont.truetype(os.path.join(FONTS, name), int(size * S))
F_TITLE, F_BODY, F_HEAD, F_SMALL, F_NUM = font("seguisb.ttf", 15.5), font("segoeui.ttf", 14), font("seguisb.ttf", 16), font("segoeui.ttf", 13), font("segoeuib.ttf", 12)

LANE_COLORS = {"person": "#FDE9D3", "app": "#DCEBFA", "server": "#E3F3E1", "api": "#EFE3F6"}
BLUE, INK, GREY = "#0B63C5", "#1B1B1B", "#5A5A5A"


def wrap(draw, text, fnt, max_px):
    lines, cur = [], ""
    for word in text.split():
        trial = (cur + " " + word).strip()
        if draw.textlength(trial, font=fnt) / S <= max_px or not cur:
            cur = trial
        else:
            lines.append(cur); cur = word
    if cur: lines.append(cur)
    return lines


def arrow(d, x1, x2, y, colour, dashed):
    direction = 1 if x2 > x1 else -1
    a, b = x1 + direction * 4, x2 - direction * 4
    if dashed:
        x = a
        while (x - b) * direction < 0:
            e = x + direction * 7
            if (e - b) * direction > 0: e = b
            d.line([(x * S, y * S), (e * S, y * S)], fill=colour, width=int(1.8 * S))
            x += direction * 12
    else:
        d.line([(a * S, y * S), (b * S, y * S)], fill=colour, width=int(1.8 * S))
    d.polygon([(b * S, y * S), ((b - direction * 10) * S, (y - 4.5) * S), ((b - direction * 10) * S, (y + 4.5) * S)], fill=colour)


def render(name, lanes, messages, note=None):
    """lanes: [(label, kind)]. messages: [(from, to, title, detail, style)], style in
    'req', 'res', 'front' (through the browser) or 'back' (answer through the browser)."""
    measure = ImageDraw.Draw(Image.new("RGB", (10, 10)))
    n = len(lanes)
    gap = (W - 2 * PAD) / n
    xs = [PAD + gap * (i + 0.5) for i in range(n)]
    top = 70
    rows, y = [], top + 8
    for num, (a, b, title, detail, style) in enumerate(messages, 1):
        span = abs(b - a)
        avail = span * gap - 48
        tl = wrap(measure, title, F_TITLE, avail)
        dl = wrap(measure, detail, F_BODY, avail) if detail else []
        h = 14 + LINE * (len(tl) + len(dl)) + 24
        rows.append((num, a, b, tl, dl, style, y, h))
        y += h
    end = y + 6
    note_lines = wrap(measure, note, F_BODY, W - 2 * PAD - 16) if note else []
    height = int(end + 14 + LINE * len(note_lines) + 40)

    im = Image.new("RGB", (W * S, height * S), "white")
    d = ImageDraw.Draw(im)
    d.rounded_rectangle([1, 1, W * S - 2, height * S - 2], radius=10 * S, outline="#D0D0D0", width=S)
    for x, (label, kind) in zip(xs, lanes):
        for yy in range(int(top), int(end), 7):
            d.line([(x * S, yy * S), (x * S, (yy + 2) * S)], fill="#B8B8B8", width=S)
        d.rounded_rectangle([(x - gap / 2 + 14) * S, 14 * S, (x + gap / 2 - 14) * S, 54 * S], radius=8 * S, fill=LANE_COLORS[kind], outline="#B0B0B0", width=S)
        tw = d.textlength(label, font=F_HEAD) / S
        d.text(((x - tw / 2) * S, 25 * S), label, font=F_HEAD, fill=INK)

    for num, a, b, tl, dl, style, ry, h in rows:
        colour = BLUE if style in ("front", "back") else INK
        x1, x2 = xs[a], xs[b]
        left = min(x1, x2)
        tx = left + 36
        ty = ry + 8
        d.ellipse([(left + 6) * S, (ty + 1) * S, (left + 26) * S, (ty + 21) * S], fill=colour)
        nw = d.textlength(str(num), font=F_NUM) / S
        d.text(((left + 16 - nw / 2) * S, (ty + 2.5) * S), str(num), font=F_NUM, fill="white")
        # A white patch behind each line, so a lifeline does not run through the words.
        for t in tl:
            d.rectangle([(tx - 3) * S, ty * S, (tx + d.textlength(t, font=F_TITLE) / S + 3) * S, (ty + LINE) * S], fill="white")
            d.text((tx * S, ty * S), t, font=F_TITLE, fill=colour); ty += LINE
        for t in dl:
            d.rectangle([(tx - 3) * S, ty * S, (tx + d.textlength(t, font=F_BODY) / S + 3) * S, (ty + LINE) * S], fill="white")
            d.text((tx * S, ty * S), t, font=F_BODY, fill=GREY); ty += LINE
        arrow(d, x1, x2, ry + h - 12, colour, dashed=style in ("res", "back"))

    ny = end + 14
    for t in note_lines:
        d.text(((PAD + 8) * S, ny * S), t, font=F_BODY, fill=GREY); ny += LINE
    ly = height - 22
    lx = PAD + 8
    arrow(d, lx, lx + 40, ly + 7, INK, False); d.text(((lx + 48) * S, ly * S), "request", font=F_SMALL, fill=GREY)
    arrow(d, lx + 115, lx + 155, ly + 7, INK, True); d.text(((lx + 163) * S, ly * S), "answer", font=F_SMALL, fill=GREY)
    arrow(d, lx + 225, lx + 265, ly + 7, BLUE, False); d.text(((lx + 273) * S, ly * S), "through the user's browser (visible to anyone, so no secrets)", font=F_SMALL, fill=GREY)
    os.makedirs(OUT, exist_ok=True)
    im.save(os.path.join(OUT, name), optimize=True)


# Authorization Code + PKCE ---------------------------------------------------------------
render("auth-code.png",
       [("User and browser", "person"), ("Your app", "app"), ("Identity server", "server"), ("API", "api")],
       [(0, 1, "Clicks Sign in", "", "req"),
        (1, 2, "App sends the browser to /authorize", "client_id, redirect_uri, scope, state and code_challenge (the hash of a secret it just made)", "front"),
        (0, 2, "Signs in", "The identity server shows its login page and checks the password. Only it ever sees the password.", "req"),
        (2, 1, "Browser goes back to your redirect URI", "with a one-time code and the same state. The code is not a token.", "back"),
        (1, 2, "App swaps the code at /token", "code and code_verifier (the secret behind the hash), plus the client secret for a web app. Server to server.", "req"),
        (2, 1, "Tokens come back", "access token, ID token and, with offline_access, a refresh token", "res"),
        (1, 3, "App calls the API", "Authorization: Bearer <access token>", "req"),
        (3, 1, "API answers", "after checking signature, iss, aud, exp and scope. It got the signing keys from the identity server's JWKS address, once.", "res")])

# Client Credentials ------------------------------------------------------------------------
render("client-credentials.png",
       [("Your program", "app"), ("Identity server", "server"), ("API", "api")],
       [(0, 1, "Asks for a token at /token", "grant_type=client_credentials, client_id, client_secret and scope. There is no user and no browser.", "req"),
        (1, 0, "Access token comes back", "No ID token and no refresh token: there is no user to refresh for. Ask again when it expires.", "res"),
        (0, 2, "Program calls the API", "Authorization: Bearer <access token>", "req"),
        (2, 0, "API answers", "after checking signature, iss, aud and exp. The token's sub is the program itself.", "res")])

# Refresh Token -----------------------------------------------------------------------------
render("refresh-token.png",
       [("Your app", "app"), ("Identity server", "server"), ("API", "api")],
       [(0, 2, "Calls the API with the access token", "Authorization: Bearer <access token>", "req"),
        (2, 0, "401: the token has expired", "The app can also notice this itself from expires_in, and renew a minute early.", "res"),
        (0, 1, "Asks for a new token at /token", "grant_type=refresh_token, the refresh token and client_id (and the client secret for a web app). No user, no browser.", "req"),
        (1, 0, "New tokens come back", "a new access token and, because the server rotates them, a new refresh token. The old one is retired.", "res"),
        (0, 2, "Retries the call with the new access token", "The user never noticed.", "req"),
        (2, 0, "200", "", "res")],
       note="If the old refresh token is used again, the server answers invalid_grant: it treats reuse as theft. The user has to sign in again.")

# Device Code ---------------------------------------------------------------------------------
render("device-code.png",
       [("Device (no browser)", "app"), ("Identity server", "server"), ("Person, on a phone or computer", "person")],
       [(0, 1, "Asks for a code at /connect/device", "client_id and scope", "req"),
        (1, 0, "Codes come back", "device_code (secret, stays on the device), user_code (short, for the person), verification_uri and interval", "res"),
        (0, 2, "Device shows the user_code and the address", "on its screen, with a QR code if it can", "req"),
        (2, 1, "Person opens the address, signs in, enters the code and approves", "The device never sees the password.", "front"),
        (0, 1, "Device polls /token every interval seconds", "grant_type=urn:ietf:params:oauth:grant-type:device_code and the device_code. Until then: authorization_pending (keep waiting) or slow_down (wait 5 seconds longer).", "req"),
        (1, 0, "Approved: tokens come back", "access token and, with offline_access, a refresh token. access_denied or expired_token means stop.", "res")])

# Sign-up ------------------------------------------------------------------------------------
render("sign-up.png",
       [("User and browser", "person"), ("Your app", "app"), ("Identity server", "server")],
       [(0, 1, "Clicks Create account", "", "req"),
        (1, 2, "App sends the browser to /authorize", "the usual request, plus screen_hint=signup. A provider that doesn't know it ignores it.", "front"),
        (2, 0, "Sign-up page", "On the identity server, so your app never sees the password. Name, email and a long password.", "res"),
        (0, 2, "Submits the form", "The server checks it, stores only a hash of the password, and sends a link by email. It answers the same page if the address already has an account.", "req"),
        (0, 2, "Opens the link in the email", "Only the owner of the mailbox can. Until then the account can't sign in.", "req"),
        (2, 0, "Sign-in page, then back to the app", "The request that started it all continues: a code to your redirect URI, exchanged for tokens as in Authorization Code + PKCE.", "back")])

# Sign-out -----------------------------------------------------------------------------------
render("sign-out.png",
       [("User and browser", "person"), ("Your app", "app"), ("Identity server", "server")],
       [(0, 1, "Clicks Sign out", "A button that posts a form, not a link: a link can be triggered by another site.", "req"),
        (1, 2, "App ends its own session, then sends the browser to /connect/logout", "It deletes its cookie (a single-page app drops its tokens), and sends id_token_hint (which session to end) and post_logout_redirect_uri (registered at the server).", "front"),
        (2, 1, "Server ends its session and sends the browser back", "to the registered address, with the same state. Without this step the next click on Sign in would sign the person straight back in, with no password.", "back")])

# Protect your API ---------------------------------------------------------------------------
render("protect-api.png",
       [("Client", "app"), ("Your API", "api"), ("Identity server", "server")],
       [(0, 1, "Calls the API with the access token", "Authorization: Bearer <access token>", "req"),
        (1, 2, "API fetches the signing keys, the first time only", "From the discovery document and the JWKS address. They are cached, so later calls never reach the identity server.", "req"),
        (2, 1, "Keys come back", "", "res"),
        (1, 0, "API answers", "401 if the token itself fails: signature, iss, aud, exp or type. 403 if the token is fine but this caller may not do this: scope, role or owner. Otherwise the action runs.", "res")])
