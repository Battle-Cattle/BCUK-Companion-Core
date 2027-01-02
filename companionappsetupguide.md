# Companion App Integration Guide

This document explains how the "companion app" feature works in BCUK Bot, so a
local desktop/PC companion app can be built and configured to talk to it. It
covers the two ways a client gets credentials (OAuth login or manual token),
how to receive live events, and what the bot operator needs to configure.

## What it does

Each Discord user who is set up with the bot can run a small local companion
app on their PC. That app:

1. Authenticates once (via Discord OAuth or a manually-issued token) and gets
   a long-lived **bearer token**.
2. Opens a persistent **Server-Sent Events (SSE)** connection using that
   token and receives a live push every time one of their Twitch channel-point
   rewards is redeemed.

There is no polling — the bot pushes events to the app the moment a
redemption happens via Twitch EventSub.

## Architecture overview

```
 Companion App (local PC)                    BCUK Bot (server)
┌────────────────────────┐                  ┌───────────────────────────────┐
│ 1. Loopback HTTP server│  GET /companion/login?redirect_uri=...&state=... │
│    on 127.0.0.1:<port> │ ───────────────────────────────────────────────► │
│                        │                  │  -> redirects into normal     │
│                        │                  │     Discord OAuth login       │
│                        │                  │  -> on success, redirects     │
│  GET /callback?code=.. │ ◄─────────────────────  back to redirect_uri     │
│                        │  with one-time `code` + `state`                  │
│                        │                  │                               │
│ 2. POST code to        │  POST /api/companion/oauth/token  { code }       │
│    exchange for token  │ ───────────────────────────────────────────────► │
│                        │ ◄─────────────────────────────────────────────── │
│   { token: "..." }     │                  │                               │
│                        │                  │                               │
│ 3. Store token locally,│  GET /api/companion/events                       │
│    open SSE stream     │  Authorization: Bearer <token>                   │
│                        │ ───────────────────────────────────────────────► │
│   receives:            │ ◄─────────────────────────────────────────────── │
│   data: {...redemption}│   text/event-stream, one push per redemption     │
└────────────────────────┘                  └───────────────────────────────┘
```

Server-side pieces (for reference, not needed to build the client):

| File | Role |
|---|---|
| `src/web/routes/companionAuth.ts` | Loopback OAuth login entry point + code-for-token exchange |
| `src/web/routes/companionKeys.ts` | Dashboard page to view/issue/revoke a token manually (no app needed) |
| `src/web/routes/companionEvents.ts` | The SSE endpoint and in-memory push fan-out |
| `src/web/middleware.ts` (`requireCompanionKey`) | Bearer-token auth for the two API routes above |
| `src/db/companionTokens.ts`, `src/db/companionOAuthCodes.ts` | Token/code storage (only SHA-256 hashes are persisted, never plaintext) |
| `src/twitch/eventsub/twitchEventSubHandler.ts` (`handleRedemption`) | Fires the push on every channel-point redemption |

## Option A — OAuth login flow (recommended for a real app)

This is the RFC 8252 "loopback interception" pattern used by CLI/desktop
OAuth clients (same approach as `gcloud`, GitHub CLI, etc.).

**Step 1 — App starts a temporary local HTTP server**

The companion app spins up a tiny HTTP server on `127.0.0.1` on any free
port (e.g. `http://127.0.0.1:53127/callback`). It generates a random opaque
`state` string for CSRF binding and keeps it in memory. It also generates a
PKCE `code_verifier` (RFC 7636: 43–128 random unreserved characters) and
keeps it in memory; its `code_challenge` is the base64url (no padding)
SHA-256 of the verifier.

**Step 2 — App opens the user's browser to the bot's login URL**

```
GET https://<bot-host>/companion/login?redirect_uri=http://127.0.0.1:53127/callback&state=<random>&code_challenge=<challenge>&code_challenge_method=S256
```

Requirements enforced server-side (`companionAuth.ts`):
- `redirect_uri` **must** be `http://127.0.0.1:<any-port>` or
  `http://localhost:<any-port>` — anything else is rejected with a 400. This
  is a hard security requirement; non-loopback redirects are never accepted.
- `state` is required (any non-empty string) and is echoed back verbatim.
- `code_challenge` + `code_challenge_method=S256` are required. The code from
  Step 4 only exchanges with the matching `code_verifier`, so another local
  process that sees the code can't use it. Only `S256` is accepted.
- `app_name`, `device_name` and `permissions` are optional. `permissions` is a
  space- or comma-separated list of `sfx.play`, `voice.control`,
  `commands.trigger`, `commands.manage`, `raffle.start`, `videos.play`,
  `clips.create` and `companion.events`; sending none asks for `companion.events` only. The user
  sees the names and the permissions on a consent page and can untick any.

The server stashes `redirect_uri` + `state` on the user's browser session
(10-minute TTL) and redirects into the bot's normal Discord OAuth login.

**Step 3 — User logs in with Discord as usual**

Nothing the companion app needs to do here — it's the bot's existing
`/auth/discord` → Discord → `/auth/discord/callback` flow, just running in
the user's regular browser.

**Step 4 — Bot redirects back to the companion app with a one-time code**

Once Discord login succeeds, the callback detects the pending companion
OAuth state and — instead of creating a normal dashboard session — redirects
the browser to:

```
http://127.0.0.1:53127/callback?code=<one-time-code>&state=<same-state>
```

The companion app's local HTTP server receives this request. It **must**
verify the returned `state` matches what it generated in Step 1 before
proceeding. A request with no `code` or the wrong `state` (a browser retry,
or another local process probing the port) should be answered with a 400 and
ignored, while the app keeps waiting for the real redirect.

**Step 5 — App exchanges the code for a long-lived token**

```
POST https://<bot-host>/api/companion/oauth/token
Content-Type: application/json

{ "code": "<one-time-code>", "code_verifier": "<verifier from Step 1>" }
```

`code_verifier` is always required. The exchange answers `409`
`{ "ok": false, "error": "key_limit" }` when the user has too many keys; the code
stays usable.

Response:
```json
{ "token": "<64-char hex string>" }
```

Notes:
- The code is single-use and expires after **60 seconds** — exchange it
  immediately.
- On failure (expired/already used/invalid) the response is `400` with
  `{ "ok": false, "error": "Invalid or expired code" }`.
- The app should store the returned token securely (OS keychain, or at
  minimum a file with restrictive permissions) — it is the only credential
  needed from here on. It expires if left unused for too long, so the app must
  be able to send the user through login again.

## Option B — Manual token (no app-side OAuth needed)

For simpler setups, the user can skip the OAuth dance entirely:

1. User logs into the bot's web dashboard normally and visits **Companion
   App** in the nav (`/companion-key`).
2. Clicking "Issue Token" generates a new token and displays it **once** —
   it is never shown again, only its hash is stored.
3. User copies the token and pastes it into the companion app's settings.
4. A user can have several keys at once, so making a new one doesn't stop an
   older one working: revoke the old one from the same page.

This is the path to recommend if you don't want to build the loopback HTTP
server / browser-launch logic at all — just give users a paste-a-token field.

## Receiving events (both options converge here)

Once the app has a token (from either flow), it opens a persistent SSE
connection:

```
GET https://<bot-host>/api/companion/events
Authorization: Bearer <token>
```

Behavior:
- Responds with `Content-Type: text/event-stream` and stays open.
- Sends a comment-only keepalive (`: ping`) every 25 seconds — treat any
  receipt of data on the connection as "still alive."
- Sends a real event whenever the user's Twitch channel has a channel-point
  redemption:
  ```
  data: {"type":"channel_points_redemption","id":"<twitch redemption id>","rewardId":"...","rewardTitle":"...","userLogin":"...","userName":"...","userInput":"...","ackRequired":false,"redeemedAt":"2026-06-27T12:34:56.000Z"}

  ```
  `ackRequired` is true when the streamer turned on **companion
  confirmation** for the reward (on the bot's Channel Points page). The app
  then **must** acknowledge the redemption (see below) — if it reports a
  failure or doesn't answer within 3 minutes (restarted by each progress
  ping, see below), and immediately if no companion app is connected at
  all, the bot cancels the redemption on
  Twitch (refunding the viewer's points) and takes it back off the reward's
  dynamic price. A success marks the redemption fulfilled on Twitch.
- Sends an `advanced_command` event whenever one of the streamer's advanced
  commands (managed on the bot's `/advanced-commands` page) is used — from
  chat, where the viewer paid loyalty points, or free from the streamer's
  Stream Deck:
  ```
  data: {"type":"advanced_command","id":"<uuid>","commandId":7,"commandName":"Hydrate","source":"chat","userLogin":"viewer","userName":"Viewer","args":"text after the trigger","pointsSpent":100,"parameters":{"color":"red"},"ackRequired":true,"triggeredAt":"2026-06-27T12:34:56.000Z"}

  ```
  `source` is `"chat"` or `"streamdeck"` (`userLogin`/`userName` are null
  for the Stream Deck). `parameters` are key/value pairs the streamer set on
  the command. When `ackRequired` is true the app **must** acknowledge the
  event (see below) — the viewer is refunded if it reports a failure or
  doesn't answer within 3 minutes (restarted by each progress ping, see
  below), and immediately if no companion app is connected at all.
- Also sends follow/sub/resub/giftsub/raid activity events (`type` is the
  activity, plus `id`, `displayName`, `detail` and `occurredAt`).
- `401` if the bearer token is missing/invalid/revoked — the app should stop
  and prompt the user to re-authenticate (the page/manual flow above) in
  that case.
- `429` if the same token already has the maximum number of concurrent SSE
  connections open (default **3**, configurable server-side via
  `COMPANION_MAX_SSE_PER_TOKEN`) — e.g. if the app is running on multiple
  machines with the same token, or didn't clean up a dead connection.
- The app should implement reconnect-with-backoff if the connection drops
  (standard SSE client behavior — most SSE/EventSource libraries do this
  automatically).

## Other endpoints

All take the same `Authorization: Bearer <token>` header and answer with an
`{ "ok": true, ... }` envelope.

| Endpoint | Purpose |
|---|---|
| `POST /api/companion/token/revoke` | No body. Revokes the token the request authenticated with and ends its SSE connections — call it when the user logs out, so a copy of the token stops working too. `401` if the token is unknown or already revoked |
| `GET /api/companion/events/recent` | Activity events (not redemptions or commands) missed while disconnected — call after each reconnect |
| `GET /api/companion/rewards` | The streamer's Twitch channel-point rewards: `id`, `title`, `prompt`, `cost`, `backgroundColor`, `isEnabled`, `isUserInputRequired`, `companionConfirmationRequired` |
| `GET /api/companion/commands` | The streamer's advanced commands: `id`, `name`, `trigger`, `pointCost`, `isEnabled`, `companionEnabled`, `parameters` |
| `POST /api/companion/commands/ack` | Body `{"eventId":"<id>","ok":true\|false,"error":"optional text"}`. Reports whether the app ran an `advanced_command` event's actions; `ok: false` refunds the viewer. Responds `{ "ok": true, "resolved": false }` if the bot had already resolved the use (e.g. timed out), and `404` for another streamer's or an unknown event |
| `POST /api/companion/rewards/ack` | Same body and responses, with `eventId` set to a `channel_points_redemption` event's `id`. Reports whether the app ran the actions for a redemption sent with `ackRequired: true`; `ok: true` fulfils it on Twitch, `ok: false` cancels it and refunds the viewer |
| `POST /api/companion/commands/progress` | Body `{"eventId":"<id>"}`. Sent while the app is still running an `advanced_command` event's actions (the Shell sends one a minute): restarts the 3-minute acknowledgement timeout, so long actions (e.g. Delay actions) aren't refunded mid-run. Responds `{ "ok": true, "extended": false }` once the bot is no longer waiting for the event, or after it has been held for 2 hours in all; `404` as for `/ack` (including from a bot that predates progress pings). The Shell stops pinging on either |
| `POST /api/companion/rewards/progress` | Same body and responses as `/commands/progress`, for a `channel_points_redemption` event sent with `ackRequired: true` |

## Bot actions

The same bearer token can ask the bot to do things, if it holds the permission.
Core's `CompanionClient` has a method for each.

| Endpoint | Permission | Body and response |
|---|---|---|
| `GET /api/key` | any valid key | `{ name, permissions, expiresAt, owner: { displayName }, servers: [{ guildId, name, status, regenerateRequired }] }` |
| `GET /api/streamdeck/sfx` | `sfx.play` | `{ triggers: [{ triggerCommand, categoryName, description }] }` |
| `POST /api/streamdeck/sfx` | `sfx.play` | `{ command }` → `{ file }` |
| `GET /api/streamdeck/voice/channels` | `voice.control` | `{ guilds: [{ guildId, guildName, channels: [{ id, name }] }] }` |
| `POST /api/streamdeck/voice/join` | `voice.control` | `{ channelId }` |
| `POST /api/streamdeck/voice/leave` | `voice.control` | `{ guildId }`, or `{}` for wherever the user is |
| `GET /api/streamdeck/advanced-commands` | `commands.trigger` or `commands.manage` | `{ commands: [{ id, name, trigger, pointCost, isEnabled }] }` |
| `POST /api/streamdeck/advanced-commands/trigger` | `commands.trigger` | `{ commandId }` |
| `POST /api/streamdeck/advanced-commands/enabled` | `commands.manage` | `{ commandId, enabled }` → `{ isEnabled }`; leave `enabled` out to toggle |
| `POST /api/streamdeck/raffle` | `raffle.start` | `{ amount }` |
| `POST /api/streamdeck/clip` | `clips.create` | no fields; clips the key owner's live stream. `409` `stream_offline` or `clip_not_authorised`, `429` `clip_cooldown` or `rate_limited`, `502` `clip_failed`, `403` `not_a_streamer` |
| `GET /api/streamdeck/shared-videos` | `videos.play` | `{ videos: [{ id, name, ready, connected }] }` |
| `POST /api/streamdeck/shared-videos/trigger` | `videos.play` | `{ videoId }` → `{ triggered, reached, reason }` |

Refusals: `401` `key_expired` (unused for too long) or `Unauthorized` (revoked)
mean logging in again. `403` `missing_permission` (with `permission`) and `403`
`Key not approved for this guild` / `for any guild` don't end the login.

`POST /api/streamdeck/clip` answers once Twitch accepts the clip, before it's
ready. A clip that then never becomes available is reported in chat only, so an
app that acknowledges a redemption or command on this answer won't refund it.

## Error reference

| Status | When | App should... |
|---|---|---|
| 400 (`/companion/login`) | Missing/invalid `redirect_uri` or `state` | Fix the request — this is a client bug, not a runtime condition |
| 400 (`/api/companion/oauth/token`) | Code missing, expired (>60s), or already used | Restart the login flow from Step 2 |
| 401 (`/api/companion/events`) | Token missing, revoked, or never issued | Prompt the user to re-authenticate / re-issue a token |
| 403 `missing_permission` (`/api/companion/events`) | The token lacks `companion.events` | Stop retrying and ask the user to log in again |
| 429 (`/api/companion/events`) | Too many concurrent connections for this token | Close other connections, or back off and retry |
| 500 | Server-side DB error | Retry with backoff |

## Server-side configuration (for whoever deploys the bot)

No new required environment variables — the feature works out of the box
once the migration below is applied. One optional tunable:

| Env var | Default | Purpose |
|---|---|---|
| `COMPANION_MAX_SSE_PER_TOKEN` | `3` | Max concurrent SSE connections per token (per-user, not global) |

**Database migration required** (`migrations/companion_app_tokens.sql`) —
adds two tables:
- `companion_app_tokens` — one row per Discord user, stores only the
  SHA-256 hash of their current token plus `created_at`/`revoked_at`.
- `companion_oauth_codes` — short-lived one-time codes used only during the
  OAuth exchange (60s TTL, single-use).

Run this against the bot's database before the feature will work.

## Security properties worth telling the client about

- Only token/code **hashes** are ever stored — even with DB access, no one
  can recover a usable token from storage.
- The OAuth `redirect_uri` is restricted to loopback addresses
  (`127.0.0.1`/`localhost`) only, per RFC 8252 — prevents the authorization
  code from being redirected to an attacker-controlled host.
- The one-time code exchange and token issuance happen in a single DB
  transaction — a code can't be "burned" without successfully producing a
  usable token.
- A user can have several keys at once; issuing a new one doesn't revoke the
  others. An app should revoke a token it was issued and then replaces, and the
  user can revoke any key from the dashboard. After a browser login, Core tries
  to revoke the old token only if its token store knows a browser login issued
  it, and says if the bot didn't confirm it. A pasted token is left alone, as
  another device may share it. A custom `ITokenStore` that doesn't implement
  `SaveFromBrowserLogin` and `IsFromBrowserLogin` can't tell, so Core revokes
  nothing and gives no warning: such an app has to manage old keys itself.
