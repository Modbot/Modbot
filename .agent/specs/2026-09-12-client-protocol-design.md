# Modbot Companion Protocol

- **Date:** 2026-09-12
- **Status:** Draft, awaiting review
- **Covers:** the wire contract between `Modbot.Companion` (and the overlay) and a Modbot server
- **Depends on:** foundation §2.7.3 (API versioning), §4.4 (`IModbotClock`), §5.3 (fact schema), §5.7.1 (dedup)
- **Consumers:** M3 client and overlay

---

## 1. What this protocol is for

One moderator's Windows client talks to **several** Modbot servers at once (M3 §5.5), each possibly on
a different version, over a home internet connection, while VRChat is running.

Everything below follows from those four facts.

### 1.1 Design constraints, in priority order

1. **Never lose a fact.** A dropped connection must cost latency, not data. The client buffers and
   replays (M3 §5.3), so the protocol has to make replay safe.
2. **Never block VRChat.** The client shares a machine with a game that wants every core and every
   spare gigabyte. Chatty, synchronous, or memory-hungry designs are disqualified.
3. **Degrade, don't fail.** A server that is slow, down, or mid-deploy must produce stale overlay
   data, never a blank one (M3 §6.0.3).
4. **One client, many servers, different versions.** No design may assume a single peer or a single
   version.

### 1.2 Why not a websocket

A persistent duplex connection is the reflex answer and it is the wrong one here.

Presence events are **bursty and low-volume**: a burst on instance entry, then a trickle. Holding
open connections to three servers for hours to carry a few events per minute costs reconnection
logic, heartbeats, and a proxy-compatibility surface, in exchange for latency nobody is measuring.

More decisively: **a websocket makes the offline case the exception.** With batched HTTP, "buffer and
send later" is the same code path as "send now" with a different timer — replay is not a special
mode. With a socket, offline handling is a second implementation that only runs when things are
already going wrong, which is exactly when you want the least-exercised code path to not exist.

Plain HTTP also crosses corporate proxies, captive portals and VPNs that break websockets, and those
are real conditions on a moderator's laptop.

**Decision: batched HTTP POST, client-initiated, with long-poll only where the overlay genuinely
needs push (§6).**

---

## 2. Transport and framing

| | |
|---|---|
| Transport | HTTPS. Plain HTTP is refused by the client, not merely warned about. |
| Encoding | JSON, `application/json`, UTF-8 |
| Compression | `Content-Encoding: gzip` on batches above ~4 KB. The server must read both (§7.1) |
| Auth | `Authorization: Bearer <device token>` (§3) |
| Versioning | `/api/v{n}/client/...`, with `n` negotiated per server (§2.1) |

All timestamps are **RFC 3339 with an explicit offset**, and are **server time** — the client applies
its measured clock offset before sending (§5). VRChat's own log has no timezone at all, which is the
problem this rule exists to contain.

### 2.1 Version negotiation happens once per server, at pairing

The client reads `GET /api/version` (unauthenticated, already built), compares the server's
`apiVersionMinimum..apiVersion` against its own supported range, and stores the highest mutually
supported version alongside that server's pairing.

It re-negotiates when a request returns `409 Conflict` with `code: "api_version_unsupported"` —
which is what a server returns after being upgraded past the client's range, rather than failing
requests in a way the client would read as transient.

**No content negotiation headers, no per-request version.** The version is a property of the pairing.

---

## 3. Authentication

**Device tokens**, per M3 §4: ingest-scoped, one per device **per server**, individually revocable.

### 3.1 Pairing

```
  moderator, in a browser          client                          server
  ───────────────────────         ──────                          ──────
  opens <server>/pair, signed in
  page asks for a code       ─────────────────────────────▶  POST /api/companion-devices/pairing-code
                             ◀─────────────────────────────  { code, expiresAt }   (cookie auth)
  page builds the pairing token:
    base64url {"server": origin, "code": code}
  "Open in Modbot" =
    modbot-companion://pair?token=…  ──▶  Windows starts the client
                                       with the link; a running copy
                                       receives it over a local pipe
                                  client checks the token, then
                                  POST /api/v1/companion/pair
                                  { code, companionVersion, platform }
                                                            ──▶  validates code
                                                            ◀──  { deviceToken,
                                                                   managedGroupId,
                                                                   serverTime }
```

- The **code** is short, single-use and lives five minutes; the **token** is long and never
  displayed. A token that a human has to read or retype ends up in a Discord message.
- **The pairing token is the code plus the address, and nothing longer-lived.** It travels in a
  URL, and URLs land in browser history, shell logs and Windows' record of protocol launches. A
  code found there later is worthless; a device token would not be. `server` is the browser's own
  origin, because the address the moderator reached the page at is one that reaches the server,
  while a server behind a proxy often does not know its own public name.
- **The same token has a second route.** "Copy pairing token" on the page and a paste box in the
  client carry the identical bytes, for a browser that will not hand a `modbot-companion://` link to
  another program. One code path in the client; the link is unwrapped and then treated as a paste.
- **The client checks the token before any request.** An `https` origin only (plain `http` to
  loopback is the one exception, for testing on the same PC), no path, query, fragment or user
  name; a code that looks like a code; a size bound checked before decoding. A link is untrusted
  input from wherever the browser got it.
- **There is no device name.** A moderator's own label for their machine told the operator
  nothing they could act on; whose device it is (from the code), platform, version and last-seen
  answer every question the settings list is asked. Older clients that still send `deviceName`
  are not refused — the field is ignored.
- **Pairing starts from the client too.** "Pair with a server" opens the pairing page, by default
  `https://my.modbot.co/go?redir=/pair` (central services §2), which forwards a signed-in moderator to their
  own server's `/pair`. A group can point the button at its own server through the client's
  optional `settings.json`. The client never needs to know the address; the token carries it.
- The client is **single-instance**. The copy Windows starts to deliver a link hands it to the
  running copy over a named pipe (current user only, bounded, one message per connection) and
  exits. The scheme is registered under `HKCU\Software\Classes\modbot-companion` on every start —
  per-user, no elevation, and the only registry key the client touches. **Confirmed working on
  Windows 11 on 2026-09-14**: a `modbot-companion://` link from a browser reaches a running client,
  which is the one part of this design that could not be proved by a test and had to be tried.
- `managedGroupId` comes back at pairing because the client needs it to route events **locally**
  without asking anyone (M3 §5.5.1). Asking a server "do you own this instance?" is itself the leak
  the routing rule exists to prevent.
- `serverTime` seeds the clock offset (§5) so the first report is already corrected.

### 3.2 Token handling

Stored per server using DPAPI (`CurrentUser` scope), never in plaintext. Revocation is server-side
and immediate; the client treats `401` as terminal for that pairing and surfaces it rather than
retrying — a revoked moderator's client must stop, visibly.

### 3.3 A token is tied to its owner's standing *(2026-09-30)*

Until this date a token was checked for "revoked?" and nothing else. Disabling or deleting the
moderator it was paired to left it working, it never expired, any signed-in account could make a
pairing code (including one holding no permission at all), `/pair` answered wrong codes as fast as
they came, and the staff list and revoke endpoints showed and revoked every device to anybody signed
in. A removed moderator's PC kept reading who was flagged in every instance.

- **New permission, Pair a companion (`PairCompanion`, bit 43).** Making a pairing code needs it.
  A data migration (`LetModeratorsPairACompanion`) gave it to the built-in Moderator role and to
  every role held by an account owning a working (not revoked) companion at the time, so nothing
  stopped on update; that second part was the maintainer's decision. Administrator already covers it.
- **Checked on every use** (`DeviceStanding`): the device is refused, with the same `401` as an
  unknown token, when it is revoked, when it has not been heard from for **90 days** (counted from
  last seen, or from pairing if never seen), or when its owner is missing, disabled or lacks the
  permission. The authenticator and the live stream's periodic re-check call the same code, so an
  open socket ends at its next heartbeat. The owner is also checked when a code is redeemed. The
  90 days is fixed and has no column: last-seen already says it.
- **Disable and delete revoke** the person's devices in the same transaction as the change.
  Re-enabling the account does not bring them back.
- **Last-seen is written at most every 5 minutes**, and whenever the reported version changes, in one
  conditional `UPDATE`.
- **Wrong codes are slowed per address** (`PairingSlowdown`, the sign-in slowdown's counter). Behind
  a proxy that does not pass the client address on, everybody shares one count.
- **Staff endpoints.** `GET /api/companion-devices` lists the caller's own devices, and every device,
  with the owner's name, for Manage users. `DELETE /api/companion-devices/{id}` needs the owner or
  Manage users (`403` otherwise). The web app lists them under Settings, Paired companions.
- **Self-removal.** `DELETE /api/v{n}/companion/device`, authenticated with the device's own token,
  revokes it. The client's Unpair removes the pairing locally first and then sends this once; a
  server that predates it answers `404` and the local removal stands. The protocol version is
  unchanged: the endpoint is an addition an older client never calls.

---

## 4. Ingest

### 4.1 One endpoint, one batch

```http
POST /api/v1/companion/events
Authorization: Bearer <device token>

{
  "batchId": "0f1c…",              // client-generated UUID, stable across retries
  "companionVersion": "2026.9.0",
  "clockOffsetMs": -412,           // the client's own measured correction (§5)
  "clockConfidence": "good",
  "events": [ … ]                  // 1..500
}
```

Response:

```json
{ "accepted": 37, "deduplicated": 11, "rejected": [ { "index": 4, "reason": "unknown_group" } ] }
```

**Partial acceptance is the normal case, not an error.** A batch where 11 of 48 events were already
reported by another moderator's client is a completely successful request — deduplication is
expected (M3 §5.1), not a failure to report.

### 4.2 Event shape

```json
{
  "companionEventId": "b7e2…",        // stable across retries; the idempotency key
  "type": "InstanceJoined",        // | InstancePresenceObserved | InstanceLeft | AvatarChanged | LogStopped | ClipSaved | ClientHere | Away | Back
  "occurredAt": "2026-09-12T20:14:07.412+00:00",
  "occurredBefore": null,          // non-null ⇒ it happened somewhere in (occurredAt, occurredBefore]
  "subjectId": "usr_…",            // opaque; never validated for shape (foundation §3.1.1)
  "worldId": "wrld_…",
  "instanceId": "39911",
  "groupId": "grp_…",              // the routing decision, made locally
  "data": { }                      // type-specific, small
}
```

`signedInAs` (optional) is the VRChat id of the account signed in to the client whose log the event
was read from; one PC can run several. A `LogStopped` ends every watch that PC has in the instance,
and one owed for a client closed earlier may be sent late, when the PC leaves the instance.

`InstancePresenceObserved` is the one that stops phantom bursts becoming fake joins (M3 §7.1): it
means *this person was here when I arrived*, arrival time unknown and earlier. It carries no
`occurredBefore` upper bound because there isn't one — the lower bound is unknown, not the upper.

`otherClientHere` (added 2026-11-30) is an optional top-level boolean on
`InstancePresenceObserved`, left out when false. Like `signedInAs`, it goes to paired servers only,
never to the Modbot Cloud backup. The server stores it in the fact's data under the same name.

- **Why.** The app sends each person once for the whole PC. A server reads a run of "already here"
  reports from one PC as the whole instance, and drops whoever is not in it. When a second client
  arrives where another is already reporting, its list holds only the names not sent yet, so the
  server dropped everybody else and cut their stays short, some to nothing.
- **When the app sets it.** On every "already here" report it still sends from a client while
  another client on the PC is live in the same instance and has told of people there. A PC with
  one client never sends it, and neither does the first client to report from an instance.
- **What the server does.** A marked report only adds that person. It never starts a new list, so
  it removes nobody, and it does not split a list it sorts inside. A full (unmarked) list of the
  same moment does not remove a marked person, whichever of the two sorts first. A server from
  before it ignores the field and behaves as before.
- **One full list when a watching client stops.** A marked list is safe because the other client
  was watching and reports whoever leaves. That fails when a client goes silent past
  `PresenceObserver.InstanceStaleAfter` (a freeze or a crash), is set aside because VRChat was
  started again, or walks out, while another client stays. Somebody it had told of may have left
  unseen. If it had told of anyone that no client staying there still has, and whose leave nobody
  reported, the app sends the instance once more as one **unmarked** list: everybody the staying
  clients have, all dated at the newest line among them, naming that client in `signedInAs`. The
  server removes the others by its ordinary rule, dated at the PC's last report before the list.
  The app waits until each settled client that stays has written more than a few seconds past the
  stopped client's last line, and until one of them is a client other than the stopped one: a
  client that walked out and straight back is not answered by its own roster. It sends nothing when
  nobody is left over, because a repeated list raises the alerts about flagged people again. It
  sends nothing for this either when no client on the PC is left in the instance (`LogStopped`
  covers that, as before), or when no group owns the instance. The extra list goes to servers and
  the app's own record of what was sent, not to voice, notices or the Cloud backup.

`LogStopped` (added 2026-09-14) means *VRChat's log stopped growing while I was in this instance*.
The subject, also sent as `signedInAs`, is the account that client was signed in as: the moderator,
or another account they run on that PC. `occurredAt` is VRChat's timestamp on the last line the log
wrote, or a later one when another client on the PC was still there after it, and `data` carries
that account's display name when it is known. The server stores it as `vrchat.instance.log-stopped`
and uses it to end every watch the PC has in that instance (M3 §7.4). When it is about another
instance, it never ends a watch kept for a named account: a client that really moved reports from
the new instance first, and a late report says nothing about where it is now. A watch with no named
account is still ended by any report from the PC elsewhere.

- **Sent once per stop.** The client notices after `PresenceObserver.InstanceStaleAfter` (two
  minutes, about twelve of the frame-rate lines VRChat writes every ten seconds — research note
  §1.0) and says so once. It says nothing more while the log stays stopped. It says nothing while
  another running client on the PC is still in that instance (it may owe the full "already here"
  list described above instead).
- **Sometimes owed and sent late.** A client closed while another stayed, or restarted into another
  account, can leave an account that reported from the instance with no stop said and no leave of
  its own seen. Once no client on the PC that is still writing stands in that instance, the app sends
  one `LogStopped` naming such an account, without waiting for a log of its own to go stale. So it
  can name a second account, and can follow another client's normal leave. One per instance is
  enough. It is not sent while a log that is still writing has not yet said which account it is.
- **Not a heartbeat.** Nothing is sent while the log is growing. The rejected "still here" report
  stays rejected, for the reason recorded on the server's `DeviceLocations`: a moderator's
  whereabouts are a by-product of what they observe, never something reported on a timer.
- **Only for a stop worth reporting.** For a stopped log: it must have grown while the client was
  running (a file that was already dead at startup is last night's session), it must be settled
  in an instance, and its own account id must be known. A late one is owed only for a group
  instance an account reported from while the app was running.
- **When the log starts again** in the same file — a slept laptop, a paused VM — the client sends
  its current roster once as `InstancePresenceObserved`, dated at the first new line, moderator
  included. The server ended the watch at the stop, and this is how it learns the watch started
  again. A new file is a new session and is not restated.

`Away` and `Back` (added 2026-12-06) say the moderator took the headset off and put it on again. The
client reads VRChat's own away value, which it sends over OSC (`/avatar/parameters/AFK`), and says
`Away` once when it turns on and `Back` once when it turns off. Only the headset client (Main) reports
it, and a move to another instance says `Away` again if the value is still on. The subject is the
moderator, `occurredAt` is when the value changed, and the event goes to paired servers only, never to
the Modbot Cloud backup. The server stores them as `vrchat.instance.away` and `vrchat.instance.back`;
only the who-is-watching rule acts on them (who-is-watching design, "Away").

`ClientHere` (added 2026-11-29) means *this VRChat client is in this instance too*. It is sent only
while two or more VRChat clients are running on the PC, once per visit by each client that is settled
in a group instance. The subject, also sent as `signedInAs`, is that client's own account, and
`occurredAt` is the first new line the client wrote while settled there. It is needed because a
watch for a named account is started only by a report naming it, and what several clients all see is
stored once. A log that only replayed history does not count as running, so a PC with one client never
sends it. The server stores it as `vrchat.instance.client_here`, and only the who-is-watching rule
(M3 §7.4) acts on it: it is not an arrival, no count, daily total or alert reads it, and a
companion's live feed is never sent it. A server from before it refuses only that event (§4.2.1).

`ClipSaved` (added 2026-10-01) means *the moderator saved a clip while in this instance*. The
subject is the moderator, `occurredAt` is when they pressed Save (the companion's clock, corrected to
the server's), and `data` carries `clipHash` — the saved file's SHA-256, 64 lowercase hex characters —
and `clipBytes`, its size, plus the moderator's `displayName`. Nothing else about the clip: no file
name, no path, no frame. The server stores it as `vrchat.instance.clip-saved` and refuses the event
(`malformed_event`) when either field is missing or is not what it says it is, because the hash is
what a later evidence upload is matched against (clips design spec §16, evidence spec §12.4).

- **Only the device owner's own clips.** `subjectId` must be the VRChat account linked to the Modbot
  account the device was paired to; anything else is refused as `not_the_device_owner`, and so is
  every clip from a device whose owner has no VRChat account linked. The server credits the clip to
  that account from the pairing (`savedByUserId`, `savedByUsername` in the fact), never from
  `displayName`.
- **Deduplicated by file, not by moment.** Two clips from one moderator inside the ±5 s window are
  two facts; only the same `clipHash` again (a retried batch) is the same one.

- **Only with the box ticked.** The companion sends it only when the moderator ticked *Tell the
  group's Modbot when I save a clip*, which is off by default.
- **Only to the instance's own group's server**, like every other event, and **never to Modbot
  Cloud**: the backup carries observations of other people, and this is not one.
- **Sent with the next batch**, not within two seconds: it changes nobody's whereabouts.
- **Not a credential.** The device token still cannot upload or read evidence. The fingerprint lets
  a signed-in moderator's upload be recognised as this clip; it cannot put a file anywhere.

#### 4.2.1 Old servers and new event types

A server that does not recognise a `type` rejects **that event** as `malformed_event` in the
`rejected` list and accepts the rest of the batch with a `200`. The batch is never refused as a
whole over one event, because `type` is read as a string rather than an enum.

The client treats a `200` as the server's final word on every event in the batch — accepted,
already known or refused — and removes all of them from its buffer. So a new client talking to an
old server loses exactly the `LogStopped` lines, retries nothing, and reports everything else as
before. *(2026-10-01: the client now reads `rejected` — each entry's `index` and `reason` — and
writes those events on its Events page as failed, with a note giving the reason in words, instead of
as sent. It still retries none of them.)* An old client talking to a new server simply never sends the event: its moderators' watches
end on their own leave, on the room closing, or on their presence showing up somewhere else.

### 4.3 Idempotency is the client's job, deduplication is the server's

Two different mechanisms, often confused:

| | Scope | Handles |
|---|---|---|
| **`companionEventId`** | one client | the same client retrying after a timeout |
| **Windowed dedup** (§5.7.1) | across clients | six moderators reporting one join |

A retried batch is safe because every event carries a stable id. A batch from a *different* moderator
observing the same join is deduplicated by the ±5 s window. Neither substitutes for the other, and
the server applies both.

### 4.4 Batching and backoff

- Send when the buffer reaches ~50 events, **or** 30 seconds have passed, **or** 2 seconds have
  passed since the oldest unsent arrival, departure, "already here", `LogStopped` or `ClientHere`
  was buffered — whichever comes first. Instance entry produces a burst and goes at once; people coming and going
  go within seconds, grouped with anything that lands in the same two seconds; an idle instance
  sends nothing extra, because nothing is waiting. Avatar changes do not start the two-second wait.
  *(The two-second rule was added 2026-09-14 for the Live page, which a thirty-second wait made half
  a minute stale. The client's loop ticks once a second, so "within about two seconds" is two to
  three in practice.)*
- Cap batches at 500 events, and the on-disk buffer by both size and age (M3 §5.3).
- Retry with exponential backoff and jitter, capped at ~5 minutes.

**This backoff is unrelated to §4.3's cold-stop rule**, and the distinction matters: §4.3 governs
*VRChat's* punitive limiter, where retrying extends the penalty. A Modbot server is ordinary software
under the operator's control, so ordinary backoff is correct here. Do not copy the cold-stop logic
across.

- On `429` from the *server*, honour `Retry-After` — Modbot sends it even though VRChat does not.

---

## 5. Clock synchronisation

The client corrects to server time before sending (foundation §4.4), using the SNTP round-trip
estimate:

```http
GET /api/v1/companion/time  →  { "serverTime": "2026-09-12T20:14:07.412+00:00" }

offset = ((t1 − t0) + (t2 − t3)) / 2
```

- Re-measured on pairing, on reconnect, and every few hours. Smoothed across samples; outlying
  round-trips discarded rather than averaged in.
- `clockOffsetMs` and `clockConfidence` ride on every batch, so the **server can see how much to
  trust the timestamps** instead of guessing.
- The client never steps the machine clock. The offset applies to reported timestamps only.
- The server records its own `observedAt` regardless, which is authoritative for ordering.

This is what makes the ±5 s dedup window viable at all: against raw machine clocks the window would
have to exceed worst-case skew, which would swallow the 15-second genuine rejoin it must preserve.

---

## 6. Overlay reads

The overlay renders from the client's **local cache**, never a live request (M3 §6.0.3). The client
keeps that cache warm.

```http
GET /api/v1/companion/context?instanceId=…&worldId=…   →  roster with flags, prior-action counts, staff markers
GET /api/v1/companion/user/{subjectId}       →  profile summary for one person
```

Both are **read-only and small**. The profile summary is deliberately not the full web profile: an
overlay card shows prior actions, roles, join date and current flags, and nothing that needs
scrolling in a headset.

**The roster is only as good as the watch** (M3 §7.4, changed 2026-09-14). It lists everyone present
from facts reported during the room's current watch, and nobody at all when no moderator is
watching. It used to be "last fact per person wins" over twelve hours, which kept everyone the last
moderator saw "present" for up to twelve hours after they left, because nobody is told that anyone
else left once the last moderator walks out.

> **Changed 2026-09-29: an instance is its world and its number** (`vrchat-log-format.md` §1.3.1).
> An instance number is only unique inside one world, and groups can name instances in plain words,
> so two instances in two worlds can both be called "Main" and used to share a roster and a
> flagged-join card. `context`, `ws` and `poll` now take an optional `worldId` beside `instanceId`,
> and the socket's `subscribe` message takes one too. The server matches on both when it is given
> one: the roster, whether the instance has closed, which events a connection is sent, and which
> devices a flagged-join alert is queued for (the alert gains a `worldId`, and the live events
> already carried one). A client that sends no world, or an empty one, is matched by the number
> alone, exactly as before; the server does not guess a world for it. The API version stays 1,
> because this is an addition (§6.1). A new client against a server that has not been updated sends
> a `worldId` nothing reads, and its own check drops another world's events.

### 6.1 Push, only where it earns it

One case genuinely needs push: **a flagged user joins the instance a moderator is currently in.** By
the time a 30-second poll notices, the moment has passed.

That is a **long-poll** (`GET /api/v1/companion/alerts?wait=30`), not a websocket — one endpoint, one
concern, and it degrades to a slow poll rather than to nothing when a proxy interferes.

**Everything else polls.** Roster refresh, flag updates and health all ride the normal batch cycle.

> **Revised 2026-09-16** (`2026-09-16-live-updates-design.md`). The overlay now opens a WebSocket
> (`GET /api/v{n}/companion/ws?instanceId=&worldId=&after=`) carrying every join and leave in the instance
> the moderator is standing in, flagged joins included, and falls back to long polling the same
> events (`GET /api/v{n}/companion/poll`) when the socket cannot be connected or keeps dropping —
> then tries the socket again on a schedule. The proxy argument above is answered by that fallback
> rather than by avoiding the socket. Ingest is unchanged: observations still go by batched POST,
> for the reasons in §1.2. `/alerts` stays for clients built before this; the API version does
> not change, because everything added is an addition.

---

## 7. Errors

| Status | Meaning | Client behaviour |
|---|---|---|
| `200` | Accepted, possibly partially | Drop accepted events from the buffer |
| `400` | Malformed batch | Halve and retry; an event refused on its own is dropped, logged and alarmed on — a retry loop on a permanent error is how buffers fill forever (§7.1) |
| `401` | Token invalid or revoked | Stop this pairing, surface it to the moderator |
| `409` | API version unsupported | Re-negotiate (§2.1) |
| `413` | Batch too large | Halve and retry |
| `429` | Server rate limit | Honour `Retry-After` |
| `5xx` | Server trouble | Backoff and retry; keep buffering |

Every error body is `{ "code": "...", "message": "..." }` with a stable machine-readable `code`.
**The client branches on `code`, never on `message`** — message text is for humans and will be
reworded.

### 7.1 A `400` costs one event, not a batch

*Added 2026-09-27.* Until then a `400` dropped the whole batch, and the server had nothing that
undid the gzip of §2: the framework read a compressed body as JSON, failed, and answered a bare
`400` before the events handler ran. Every batch over about 4 KB — every arrival burst — was
dropped, forty events at a time on the first production pairing.

- **The server reads the body itself**, plain or gzipped, capped at 1 MB as sent and 4 MB once
  expanded, and only after the device token is checked. A body it cannot read is a `400`
  `batch_malformed`; one over a cap is a `413` `batch_too_large`.
- **The client halves a refused batch and sends again**, as it does for `413`, and drops an event
  only when the server refuses it on its own. One bad event then costs that event. The first
  rule above is narrowed, not reversed: nothing the server keeps refusing is retried forever.
- **A bare `400` to a gzipped body is taken as an older server.** Every `400` from Modbot's own
  code carries a `code`, so one without, to a compressed batch, is the framework failing to read
  it. The client sends the same batch again as plain JSON, and sends that server plain JSON from
  then on (until it restarts), so a new client keeps working against a server not yet updated.

---

## 8. What this protocol deliberately does not do

- **No server→client commands.** The server never tells the client to do anything. The client
  observes and reports; it does not act (M3 §10). This keeps the client's behaviour fully described
  by its own source, which is what foundation §3.2's comment rule promises a suspicious reader.
- **No moderation actions.** A moderator acting from the overlay goes through the normal
  authenticated API as themselves, not through the device token — an ingest token cannot ban anyone
  (M3 §4).
- **No log content.** Parsed events only, never raw lines (M3 §3.1). *(2026-09-15: still true. The
  client also sends these same parsed events, for every instance, straight to Modbot Cloud as a
  backup — `2026-09-15-cloud-log-backup-design.md`. That is a separate flow, set only on the client's
  PC, and not part of this protocol.)*
- **Nothing about Modbot Cloud.** A server never tells its clients where their Cloud backup goes or
  whether to send it. *(2026-09-15: a revision that day added a `cloud` object and `instanceId` to
  `GET /client/time` for exactly that; they were removed the same day, before any release, and the
  answer is back to `serverTime` alone (§5). The fields were only ever additions a client could
  ignore, so the API version is unchanged.)*
- **No cross-group data.** A pairing sees exactly one group's context.

---

## 9. Open questions

1. **Long-poll timeout tuning** against real proxies and load balancers, which often cap idle
   connections below 30 s.
2. **Batch size in practice.** 50 events / 30 s / 2 s is a guess; the right numbers come from a
   busy instance with six moderators, not from reasoning.
3. **Whether `companionEventId` should be content-derived** (a hash of the logical event) rather than
   random. Content-derived would make retry idempotency work even across a client restart that lost
   the buffer's ids — worth it if restarts during a pending batch prove common.
4. **Overlay alert delivery when several servers all have something to say at once.** Rare, but the
   headset has room for one card.
