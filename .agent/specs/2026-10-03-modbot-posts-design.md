# Modbot — Posts and the Marketing tab

- **Date:** 2026-10-03
- **Status:** Step 1 (posts, the Marketing tab, Discord) built with this document; step 2 (VRChat
  group posts, §4.2b) built on 2026-10-03; step 3a (Bluesky with an app password, §4.2c) built on
  2026-10-03. Step 3b (Bluesky OAuth) and step 4 (event posts on the shared model) are designed here
  and not built.
  The owner chose every recommended answer in §10 on 2026-10-03, and added one rule: no automatic
  members-only rule; every destination is a per-post tick, unticked when the composer opens, and
  the preview is the gate.
- **Covers:** one posting system for hand-written posts and, later, the calendar's event posts:
  the tables, the shared sending rules, at most once on every site, the Discord sender, the
  Marketing tab, its composer and preview, permissions, the Settings topic, Health, facts, what
  leaves the server
- **Depends on:** the calendar (2026-09-15, pictures §15, preview §14.2, places §3), the foundation
  (§4.3 rate limits, §4.4 the clock), the Discord embeds and gateway, the VRChat page's Posts tab
- **Replaces:** the Bluesky design's `calendar_social_post` table (§6)
- **Source:** the read-only exploration report `2026-10-03-marketing-tab-design.md` (the owner's
  reports folder), which carries the facts table and sources this spec relies on

---

## 1. Why one system

A post written on the Marketing tab and a post the calendar makes for an event have the same parts:
words, maybe a picture, the sites it goes to, an id and a link on each site, at most once, Try again,
Delete. Three loops already post one-off messages to Discord and VRChat, each with its own rules for
once, refusals and Failed (`CalendarFirstJoinPost`, `CalendarFirstJoinVRChatPost`, the cancel line in
`CalendarDiscordPublisher`). One sender per site, and one list of everything that went out publicly
from Modbot, with one Health card and one pause switch, removes the copies (decision 1).

The calendar's **live copies** stay as they are: its VRChat calendar entry, its Discord event and the
channel card edited in place are not posts, because they are rewritten whenever the event changes.

## 2. Tables

### 2.1 `post`

| Column | Notes |
|---|---|
| `id` uuid | |
| `title` text null | Bold on Discord's first line; VRChat needs one (step 2); event posts fill it from the event. |
| `text` text | The words, before any destination's own text, with the event marks (§5.3). The column keeps up to 100000 characters (`Post.MaxStoredTextLength`), only a guard on what the database holds; the lengths people are held to are counted on what each site is sent (§4.1). |
| `picture_id` uuid null | A row of `calendar_cover_picture`, which holds every picture Modbot keeps for posting. The hourly sweep counts it as a use; a picture deleted under a post leaves it with none. |
| `status` | `draft`, `scheduled`, `cancelled`. Sent, Failed and Sending come from the destinations (§3). |
| `send_at` timestamptz null | When it goes. "Now" is saved as the time of saving. A draft may keep a planned time. |
| `time_zone` text | The zone the time was picked in: the browser's, or the event's for event posts (decision 13). |
| `event_id` uuid null | Set for event posts, and for a post linked to an event. |
| `kind` text null | `announced`, `reminder`, `live`, `cancelled` for posts the calendar makes (step 4); `event_date` for a calendar event's Bluesky post, one per date (added 2026-10-14, see step 4); `twitch_live` (Twitch design) and `instance_live` (§8, Live posts) for posts Modbot makes about something outside the calendar; null for hand-written posts. |
| `external_key` text null | What a post of a kind is about outside Modbot: for `twitch_live`, the Twitch stream id; for `instance_live`, the group instance's id (added 2026-10-13). Null on every other post (added 2026-10-07, Twitch design). |
| `date_starts_at` timestamptz null | The date a reminder, live or one-date cancel post is about (step 4). |
| `keep_updated` bool | Modbot edits the post on Discord and VRChat when an event in one of its lists changes (§8). Kept only while the text holds a list. |
| `lists_updated_at` timestamptz null | When Modbot last edited a site for `keep_updated`; the list shows it. |
| `version` int | Raised by every write a person makes, and by the sender's claim. The EF concurrency token (§4.3). |
| `created_by_user_id`, `created_at`, `updated_at`, `cancelled_at` | |

Two partial unique indexes keep the calendar from making a second post of one kind, without
`NULLS NOT DISTINCT`, which older PostgreSQL lacks: `(event_id, kind) WHERE kind IS NOT NULL AND
date_starts_at IS NULL`, and `(event_id, kind, date_starts_at) WHERE kind IS NOT NULL`.

A third keeps a second post from being made for one outside thing: `(kind, external_key) WHERE
external_key IS NOT NULL` (named `ux_post_kind_external_key`; one "We're live on Twitch" post per Twitch stream id, one live post per group instance id).

### 2.2 `post_destination`

| Column | Notes |
|---|---|
| `id`, `post_id` | Deleted with its post. |
| `network` | `discord`, `vrchat`; later `bluesky`, and others (`mastodon`, a web address). |
| `target` | Discord: the channel id. VRChat: the group id. Bluesky: the account's DID. Kept so an edit or delete goes to the same place after settings change. Opaque. |
| `options` jsonb | Discord: `roleId`, `publish`. VRChat: `visibility` (`group`/`public`), `roleIds`, `notify`, `imageId`, and `pictureId`, the post picture the `imageId` was uploaded from; once sent, `imageId` is what VRChat was sent, null for text only. Bluesky: `pictureId`, the post picture the Bluesky copy was made from, and `cid` once posted (no `langs` yet, §4.2c). |
| `site_picture_id` uuid null | The site's own copy of the post's picture, a row of `calendar_cover_picture`: Bluesky's small copy of the picture (step 3a). A column rather than a word in `options`, so the hourly sweep keeps it. |
| `title_override`, `text_override` | Null means the post's own. Discord's "Own text"; VRChat's "Own title" and "Own text". |
| `state` | `waiting`, `sending`, `checking`, `posted`, `failed`, `removed`, `skipped`. |
| `client_key` | Bluesky's record key, made once (step 3); later Discord's nonce. |
| `external_id`, `link` | The id on the site (opaque) and the post's https address. |
| `sent_title`, `sent_text` | Exactly what went out, for the look and the audit log. |
| `sent_at` | The last attempt, written before sending. |
| `posted_at`, `published_at` | `published_at`: when a Discord post was published to followers. |
| `error`, `error_at`, `missing_permission` | The site's own words. |
| `reply_to_id`, `remove_at` | Bluesky's reply under an earlier post; the calendar's cancel line's own removal (step 4). |
| `check_at` | When Modbot next looks on the site for a post that got no clear answer. |
| `may_be_sent` | The last attempt got no clear answer and no look has settled it: the post may be on the site. |
| `send_if_missing` | A person pressed Try again on such a post: when the look finds nothing, send. |
| `like_count`, `repost_count`, `reply_count`, `counted_at` | Bluesky only (post numbers, §4.2e): the numbers under a posted post when last counted, and when. Null until the first count. Written without raising the post's version. |
| `updated_at` | For a waiting row, when it started waiting (§4.1). |

Unique `(post_id, network)`: one Discord channel per post (decision 16).

`check_at`, `may_be_sent` and `send_if_missing` are not in the report's table; they are what the
report's "look a minute later", "Try again looks first" and "never resent on its own" need written
down, so a restart loses none of it.

## 3. States and the lists

| List | Shows |
|---|---|
| **Scheduled** | `scheduled`, a destination `waiting`, `sending` or `checking`. Soonest first. |
| **Sent** | `scheduled`, every destination `posted`, `removed` or `skipped`, at least one posted or removed. Newest first. |
| **Drafts** | `draft`. Newest change first. |
| **Failed** | `scheduled`, any destination `failed`. Also in its other list. |

Cancelled posts are left out, and shown with the **Cancelled** chip. The rule is written once in
Core (`PostRules.ListsOf`) and the list query is the same rule in SQL; the web app has the same rule
for where a saved post goes.

What a destination shows: its state, `sending` for `checking` too, or for a waiting one whose site
sends nothing now, `paused`, `off` or `notSetUp`.

## 4. Sending

### 4.1 Shared rules (`Modbot.Core/Posts`)

- **`PostRules`**: due is `scheduled`, `send_at ≤ now` (`IModbotClock`), destination `waiting`.
  Nothing is sent while Pause all posting is on, the site's switch is off, or the site is not set up
  (Discord: a server id and a connected bot); the row waits and shows why. One send per site per
  pass, at most 10 an hour per site. **Late** (decision 5): due more than an hour ago means not
  sent, Failed with "Not sent on time." and Post now. Due is the later of `send_at` and the moment
  the destination started waiting, so Try again and Post now start the hour again.
  A post of kind `twitch_live` goes stale sooner: its limit is **15 minutes**, not an hour
  (`PostRules.LateLimitFor`, Twitch design decision 3). Every sender asks it through `IsLate`.
- **`PostTexts`**: the text each site gets, the counters and Discord's mention line and bold title.
  Tidied the way Discord keeps it (`\n` line ends, trimmed), so the look compares like with like.
  The senders, the preview and the counters all use it, so the preview is what goes out.
  **Lengths are counted on what a site is sent** (`PostEventText.ForSite`), never on the stored
  text, whose marks are not sent: Discord's 2000 is on the whole message (mention, bold title and
  text), Bluesky's 300 graphemes and 3000 bytes on its post, VRChat's `Post.MaxTextLength` (8000) on
  its text, and the title's `Post.MaxTitleLength` (200) on the title. The same numbers are in the
  composer's counters (`postRules.ts`), Post now and the edit on a site, so a post cannot
  pass one and be refused by another. Only the stored-text guard (100000) measures the marks.
  VRChat documents no maximum (its API lists only a minimum of 1 for title and text), so 8000 is
  Modbot's own ceiling and the counter shows no limit, red only past it.
- **`PostClaim`**: writes `sending`, `sent_at` and exactly what is about to go out, raises
  `post.version`, saves; only then may the caller send. A post written since it was read fails the
  claim, and nothing is sent until it is read again.
- **`PostChanges`**: what Try again, Post now and Cancel post do to the destinations.

### 4.2 Discord (`Modbot.Discord/Posts`)

- **The message**: `<@&role>` on its own line when a role is picked, then `**Title**`, then the text.
  The picture goes as a file. One role, never @everyone; pinged on the first send, never on an edit.
- **Publish to followers**: Announcement channels only; `CrosspostAsync` once the post is in. A
  refusal leaves it Posted and says Not published; Try again does that step alone.
- **Gateway**: `SendPostAsync` (sends with `RetryMode.AlwaysFail`, says when the answer is not clear),
  `EditPostAsync` (text only, keeps files, pings nobody), `PublishAsync`, `ReadRecentAsync`.
- **At most once** (decision 3, A):
  1. Claim, then send.
  2. An id: `posted`.
  3. A clear refusal (4xx other than 429): `failed` with Discord's words.
  4. A rate limit, or the channel could not be looked up: nothing was made; back to `waiting`, its
     waiting time unchanged, and not tried again for two minutes (`check_at`), so the posts due
     after it are not held up.
  5. No answer, a timeout, a 5xx: `checking`, `may_be_sent`. A minute later, read pages of 50
     messages after a Discord id made from `sent_at` minus a minute, up to four, until a message
     later than `sent_at` plus two minutes has been seen, or the channel's newest once those two
     minutes are over (the whole window): Discord can still make the message after a 5xx, so the
     channel's end before then is not an answer, and the look comes back just after the window.
     A channel id must still be one of the settings server's listed channels at send time;
     otherwise Failed, "That channel is not in the Discord server.", nothing sent.
     A message by the bot whose text equals `sent_text`, with the same number of files, held by no
     other destination, is adopted as `posted`.
  6. Nothing found in the whole window: `failed`, "Discord did not take the post.".
  7. The look cannot be made, or the pages ran out before the window did: stays `checking`, looked
     for again in 15 minutes; an hour after the looking began (the unclear answer, or Try again),
     `failed`, "Could not check the channel.". Not found is never an answer until the whole window
     was read.
  8. A row left `sending` for two minutes was cut off by a restart: it is looked for, never resent.
  9. **Never resent by itself.** Try again on a post that may be on Discord looks first, and sends
     only when it is not there.
- **The loop**: `PostDiscordService`, every 20 seconds while the bot has a ready session; a sibling
  of the calendar's Discord loop with the same shape, so a calendar pass that throws does not hold
  posts up.
- **Later hardening**: a direct REST create with `nonce = client_key` and `enforce_nonce = true`.

### 4.2b VRChat (`Modbot.VRChat/Posts`, step 2)

- **The request**: `CreateGroupPostRequest(imageId, roleIds, sendNotification, text, title,
  visibility)`. The title is the destination's own or the post's, and VRChat needs one: a post
  without is refused when saved ("VRChat needs a title.") and Failed at send time if one slips
  through. Visibility `group` (the default) or `public`; roles only with `group`, opaque ids;
  `sendNotification` is Notify members, unticked to start, on the first send only.
- **The picture** (decision 14): only while VRChat picture uploads are on. When VRChat is ticked on a
  post with a picture, the composer asks `POST /api/posts/vrchat-picture`, which sends the kept
  picture through the existing `files.upload` path (`VRChatPictureUploads`, PNG or JPEG, one a
  minute, never retried) and answers with the file id; the composer keeps it as `imageId`, with the
  picture it came from. The server keeps it only while uploads are on and the post has that picture,
  and the sender sends it only while uploads are still on and it is still the post's picture; it
  writes on the row what VRChat was sent, so an edit sends that again. A refused upload is said in
  the VRChat section, and VRChat gets the text only. Whether VRChat takes a gallery file as a
  post's `imageId` is not checked (§9).
- **Calls**: through `IVRChatGate`, `...WithHttpInfoAsync`: `AddGroupPost` on
  `groups.posts.write` and `GetGroupPosts` on `groups.posts`, both at background priority. No id is
  checked for shape. The target is the managed group when the post was saved, and must still be the
  managed group at send time ("That group is not Modbot's VRChat group." otherwise).
- **At most once** (decision 4, A):
  1. Claim (`PostClaim`: `sending`, `sent_at`, `sent_title`, `sent_text`), then send.
  2. An id: `posted`, with the group's posts page as the link (its shape not checked, §9).
  3. A 429, or a call the gate never sent (a cold stop, a sign-in waiting, not configured, a name
     that did not resolve, a sign-in VRChat refused, one that needs a two-factor code): nothing was
     made; back to `waiting`, its waiting time unchanged, not tried for two minutes, and then only
     as the gate allows. Modbot never sends a 429 again; the gate's cold stop decides. The sign-in
     answers count whatever their status, since it is the sign-in's (a refused password is a 401);
     a timeout, a lost connection and a Cloudflare page do not, since the call may have reached
     VRChat. When one that waits turns late, its Failed words are "Not sent on time." and then the
     reason from this wait (added 2026-10-03, after a refused sign-in sat in Checking for an hour).
  4. A 5xx, a 408, a timeout or lost connection, or success with no id: `checking`, `may_be_sent`.
  5. Any other 4xx: `failed` with VRChat's `error.message`; a 403 for a missing group permission
     also writes `missing_permission` (`group-announcement-manage`), shown on the post and on Health.
  6. **The look**, two minutes after the attempt and never before the window ends: pages of 20 of
     the group's posts, newest first, at most five, until a post older than the attempt less two
     minutes, or the end of the list, has been seen (the whole window). A post is ours when its
     author is `Settings.VRChatAccountUserId`, its title and text equal what was sent once both are
     cut down to letters and digits (`PostTexts.SameWords`, VRChat rewrites characters), its
     `createdAt` is no earlier than `sent_at` less two minutes, and no other destination holds its
     id. Found: `posted`, adopted.
  7. Not found after the whole window: `failed`, "VRChat did not add the post.", still
     `may_be_sent`. A look that could not be made, or pages that ran out first: stays `checking`,
     looked at again in 15 minutes (two when the gate never sent the read), and an hour after the
     looking began `failed`, "Could not check the group's posts.". Not found is never an answer
     until the whole window was read. A post by Modbot's account with the same words and no
     `createdAt` may be this one or an older one: never adopted and never not found; it is treated
     as a look that could not be made, with "A post with the same words in the group has no time on
     it.", so Try again looks again rather than sending a second copy. Every post read on localhost
     carried `createdAt`; this guards the case where one does not.
  8. **The audit log adopts too**: each pass, a destination `checking`, or `failed` and
     `may_be_sent`, sent in the last day, is matched by the same rule against the audit-log sync's
     `vrchat.group.post.create` facts (author, title, text, time; the post's `not_` id is the
     subject). No request to VRChat.
  9. A row left `sending` for two minutes is looked for, never resent. **Never resent by itself**;
     Try again looks first.
- **The loop**: `CalendarService` runs `PostVRChatSender` every 15 seconds in a loop of its own, so a
  calendar write waiting in the gate never holds a post up. One send a pass, at most 10 an hour, the
  same late rule, held by Pause all posting, the VRChat posts switch, and a VRChat not set up (a
  managed group and a saved VRChat login, the calendar's own rule).
- **Edit and delete after**: `IVRChatPostActions` (in Core, like `IDiscordPostActions`), made at
  once through `GroupPosts` at interactive priority, one request each, never sent again. An edit
  sends the whole post again, with the `imageId` it went with, and `sendNotification: false`; it
  needs a title. A delete VRChat answers 404 for counts as done. The row is written with
  `WriteAfterSiteAsync`, as for Discord.
- **The VRChat page's Posts tab stays** (decision 17).

### 4.2c Bluesky (`Modbot.Core/Bluesky`, `Modbot.Api/Features/Posts`, step 3a)

Built from the Bluesky design report (2026-10-03, §3.1, §3.4, §3.5), mapped onto the shared tables
as the marketing report's §2.6 says: `record_key` is `client_key`, `account_did` is `target`, the
post's `at://` address is `external_id` and its content id `options.cid`.

- **Sign-in: an app password**, or a sign-in with Bluesky (OAuth, step 3b, below). A value not shaped like one
  (four groups of four letters or digits, case ignored) is refused with "Use an app password.", so
  the main password is never kept. Settings → Bluesky (Connections, Manage settings):
  `GET/PUT/DELETE /api/settings/bluesky` and `POST …/check`, audited as `bluesky` with the app
  password as a secret. Columns on `settings`: handle, DID, server, the app password and the
  session (both encrypted), what Check found (`checked_at`, display name, `automated`, problem),
  `posting_on` (off to start, on only over a Check that passed), `stopped_until`, and the sign-in
  guard (`sign_in_refused`, `signed_in_at`, `sign_ins_day`, `sign_ins_used`).
- **Finding the account** (`BlueskyIdentity`): handle → DID through `public.api.bsky.app`'s
  `resolveHandle`, then the handle's own `/.well-known/atproto-did`; the DID document from
  plc.directory or `did:web`'s host; the server is `#atproto_pds` of type
  `AtprotoPersonalDataServer`, https on port 443 with no path. The handle is checked both ways
  (the document lists `at://handle`). Every call is on the named client `bluesky`, the guarded handler
  (`PictureLinks.GuardedHandler`): public addresses only, no redirects, proxy or cookies.
- **Check** never posts: find the account, `getSession` on the saved session (no sign-in when it
  works), otherwise sign in, then read `app.bsky.actor.profile/self` with `getRecord` for the
  display name and the `bot` self-label ("Automated: Yes/No", decision 10). The design named
  `getProfile`; the profile record is read instead because the self-label is in it and the read
  needs neither a sign-in nor Bluesky's app view.
- **The session has one owner** (`BlueskySession`, a singleton with a lock): the loop, Check and
  Delete all get their sign-in there. An access token within five minutes of its `exp` is
  refreshed; the new pair is written (one `UPDATE` of its own column) before it is used. A failed
  refresh signs in with the app password, at most once in 10 minutes and 20 times a UTC day,
  counted before the call. A refused app password sets `sign_in_refused`: nothing signs in until a
  new one is saved, which also lets the next sign-in go at once. A 429 anywhere sets
  `stopped_until` to `ratelimit-reset` (15 minutes when Bluesky names no time; never under one
  minute or over 24 hours) and nothing goes to Bluesky before then, Check and read-backs included.
- **At most once**: the destination gets a TID (`Tid.Next`, from `IModbotClock` with a random
  10-bit clock id) before its first claim, kept for every try. `putRecord` at that key with
  `swapRecord: null`; `createdAt` is set fresh on each real send (feeds sort by it).
  1. 200: `posted`, link `https://bsky.app/profile/{did}/post/{key}`.
  2. `InvalidSwap`: `getRecord` at the key; found, `posted` (adopted). Not found, Bluesky has
     contradicted itself, so the row is marked `options.keyTaken` and Failed, "Bluesky says this
     post is already there, but could not show it.", `may_be_sent`: from then on it is only read
     back (Try again included) and taken if found, never put again. A read that could not be made
     leaves it `checking`, still marked.
  3. No answer, a timeout, a 5xx: `checking`, `may_be_sent`, read back a minute after the attempt.
     Found: `posted`. `RecordNotFound`: back to `waiting` under the same key, its waiting time the
     attempt's (Try again's: now), so it is sent again within the hour or turns Failed, "Could not
     reach Bluesky.". The read could not be made: read again in two minutes; an hour after the
     looking began, Failed, "Could not reach Bluesky.", still `may_be_sent` (Try again reads back
     first).
  4. 429, an ended token, no answer to the picture upload: nothing was made, back to `waiting`, its
     waiting time unchanged, tried again after the stop or two minutes.
  5. Any other refusal: Failed with Bluesky's words.
  6. A row left `sending` two minutes is read back, as in 3.
- **Text, facets, card** (`BlueskyText`, `BlueskyPostRecord`): Bluesky gets its own text when it has
  one, otherwise the title on its own line and the text (`PostTexts.Bluesky`). 300 graphemes
  (`StringInfo`) and 3000 UTF-8 bytes, else "The Bluesky text is longer than 300 characters.", at
  save and at send. Facets for `http(s)://` links and `#tags` only, by UTF-8 byte offsets; an
  `@handle` stays text, never a mention (facts 13, 24). A post with a picture carries
  it in full (`app.bsky.embed.images`, one image: the blob, `alt` the post's title or empty, and
  `aspectRatio` read from the JPEG or PNG header when it can be) and has no link card; the link
  stays a facet in the text. The picture is a JPEG of at most 1,000,000 bytes and 2000 pixels on its
  longer side, made in the browser from the post's picture (`smallJpeg`), kept with
  `POST /api/posts/picture` as `site_picture_id`, uploaded with `uploadBlob` just before
  `putRecord`. A calendar date's picture is the event's cover, whose row also keeps the Bluesky copy
  (`bluesky_bytes`, put with `PUT /api/calendar/cover/{id}/bluesky`); a cover with no copy goes as
  itself when it is 1,000,000 bytes or smaller, else the post keeps its link card with no picture.
  Covers chosen before the copy existed are caught up by the browser: when an editor opens the
  Calendar page, it reads `GET /api/calendar/covers/needing-bluesky-copy` (covers a not-deleted
  event uses, with no copy, over 1,000,000 bytes or not a JPEG; at most 20, newest first), then one
  at a time fetches each cover, makes the copy with `smallJpeg` and puts it. Silent; a failure is
  tried again on the next visit. There is no server picture library.
  A post with no picture and a link gets the card Modbot builds for the first link: title the post's
  title (or the link's host), description empty, no picture. Lexicon checked 2026-10-14
  (`app.bsky.feed.post` embed union; `app.bsky.embed.images`: at most 4 images, `alt` required,
  `aspectRatio` optional, blob up to 2,000,000 bytes); Modbot keeps its own 1,000,000-byte limit.
- **The loop**: `PostBlueskyService`, every 30 seconds, registered by the host with
  `AddBlueskyPosting` (the pass is scoped in `ApiSurface`). `PostBlueskySender` lives in
  `Modbot.Api/Features/Posts`, not in `Modbot.Core/Bluesky` as the marketing report placed it: its
  facts go through the analytics fact writer, which Core cannot reference. The client, the session
  and the text rules stay in Core. One send a pass, at most 10 an hour,
  the same late rule, held by Pause all posting, the Posting switch and `PostSites.BlueskyReady`
  (an account, its server and app password, a Check with no problem, no refused app password).
  Read-backs still run while posting is paused or off (not while Bluesky limits Modbot): they post
  nothing, only read the post's own key with no sign-in, so a pause has nothing in them to hold
  back; and a post Bluesky may already have is settled as Posted or not, rather than showing
  Sending… for as long as posting stays paused.
- **Delete after**: `IBlueskyPostActions` (Core), `deleteRecord` on the account in Settings only
  ("That post is on another Bluesky account." otherwise), one call at once, a refused token
  refreshed and asked once more, `RecordNotFound` counted as done, written with
  `WriteAfterSiteAsync`. **No edit**: Bluesky cannot edit posts.
- **Sign in with Bluesky (step 3b)**, built from the Bluesky design report's "Can a self-hosted
  Modbot do OAuth?" (facts 4–7). Offered only when Settings → Server's public address is https with
  the default port and a host name (`BlueskyOAuth.Offered`); otherwise Settings → Bluesky shows only
  the app password, with no words about it. Modbot is a **confidential client**: its client document
  is `{public}/oauth/bluesky/client-metadata.json` (also its client id; a web client,
  `private_key_jwt` with ES256, `dpop_bound_access_tokens`, one redirect
  `{public}/api/bluesky/callback`, and `jwks` with the public half of Modbot's own signing key). That
  key is made on first use and kept encrypted in `settings.bluesky_oauth_key_encrypted`; only its
  public half is ever served. `POST /api/settings/bluesky/sign-in` (Manage settings) finds the
  account from the handle both ways, as Check does, reads the account server's
  `/.well-known/oauth-protected-resource` for its sign-in server, whose own
  `/.well-known/oauth-authorization-server` must name the same issuer, and pushes the request (PAR)
  with PKCE (S256), a state, `login_hint`, a client assertion (`iss`/`sub` the client id, `aud` the
  issuer, fresh `jti`, `iat`/`exp` from `IModbotClock`) and a DPoP proof made with a new key for this
  sign-in. The waiting sign-in (state, verifier, DPoP key, issuer, token address, DID, handle,
  server, scope, who started it, when) is one encrypted JSON in
  `settings.bluesky_oauth_pending_encrypted`, good for ten minutes. A callback with another state,
  or from another person, leaves it alone (the callback is open to anyone, and a junk request must
  not wipe a sign-in under way); the matching one takes it with one conditional `UPDATE` and goes on
  only if that changed exactly one row, so a page loaded twice says "already used". `GET /api/bluesky/callback` finishes only with the same state, `iss` equal to
  the issuer, the same signed-in Modbot account still holding Manage settings, and a token answer
  whose `sub` is the DID the handle named ("Bluesky signed in another account than this handle."
  otherwise); it then writes the session under the session owner's lock
  (`BlueskySession.SignedInWithBlueskyAsync`: tokens, DID, handle, server, `bluesky_oauth_signed_in`,
  the app password forgotten), reads the profile as Check does, and sends the browser to
  `/settings?bluesky=<word>#bluesky`. One way of signing in at a time: saving an app password, or
  another handle, ends a sign-in with Bluesky.
  - **Scopes**: `atproto repo:app.bsky.feed.post?action=create&action=update&action=delete
    repo:app.bsky.actor.profile?action=create&action=update blob:image/*` (`putRecord` needs both
    create and update in the reference server; the picture is an image blob; the profile pair is
    for Pin the next event, added 2026-10-14: a sign-in made before that lacks it and the pin fails
    with Bluesky's refusal until Sign in with Bluesky is done again). A sign-in server that answers `invalid_scope` is asked once more with
    `atproto transition:generic`. The client document lists both. **Whether bsky.social takes the
    narrow scopes is unchecked.**
  - **DPoP**: every call with a sign-in-with-Bluesky token goes as `Authorization: DPoP` with a
    proof (`htm`, `htu`, `iat`, `jti`, `ath`, the server's last nonce) signed with the sign-in's own
    key. A server answering `use_dpop_nonce` (400 from the sign-in server, 401 with
    `WWW-Authenticate` from the account's server) gets the same call once more with the nonce it
    gave; that is the protocol, not a retry, and a 429 is still never sent again. Nonces are kept in
    memory by server.
  - **One session owner for both**: the tokens go in the same `bluesky_session_encrypted`, with the
    issuer, token address, client id, DPoP key, `expires_in` end and granted scope beside them. A
    token in its last minute is renewed at the token address (`grant_type=refresh_token`, the same
    DPoP key, a new client assertion) and the new pair written before it is used, as the
    app-password session does. A renewal refused ends the sign-in: `sign_in_refused` set, the tokens
    gone, "The Bluesky sign-in has ended.", and nothing signs in with a password in its place. The
    sign-in guard counts app-password sign-ins only. Posting itself is unchanged.
  - Every call, the two documents included, is on the guarded `bluesky` client; an endpoint must be
    https on 443 on a public host. `LogSecrets` also blanks `dpop`, `verifier` and `jwk` fields and
    `DPoP` values.
- **Composer**: a Bluesky chip (Off / Not set up, both leading to Settings → Bluesky), a Bluesky
  section with Own text (prefilled with the title and text) and a "Bluesky 212 / 300" counter
  counted with `Intl.Segmenter` (the server decides), and a preview drawn from `POST
  /api/posts/preview`'s `bluesky`: the account's name and handle, the text with links and tags
  coloured, the card. Settings → Posts mirrors the Posting switch as "Bluesky posts". With Bluesky
  ticked and no account found yet, the preview and the save say "Bluesky is off." while Posting is
  off and "Bluesky is not set up." otherwise, in the chip's own order (phase-2 finding of 3a: it
  used to say "No Bluesky account is set up yet." even while the chip said Off).
- **Not in 3a or 3b**: `langs` (no language picker), pictures beyond the card, the event kinds and
  the Cancelled reply (step 4). (2026-10-16: the calendar's Bluesky post now carries `langs`, with
  who can reply and quote settings.)

### 4.2d Bluesky weekly line-up (added 2026-10-14)

One Bluesky post a week that lists the next seven days' dates (Settings → Bluesky, Weekly line-up).
It is an ordinary `post` of kind `lineup` with one Bluesky destination, so `PostBlueskySender` and its
rules apply unchanged: one record key before the first try, the read-back, the hourly cap, the late
rule, Posting, Pause all posting, and a 429 never tried again. A failed one shows on Health.

- **Settings**: `bluesky_lineup_on`, `_day`, `_hour`, `_time_zone` (null = UTC; the app has no single
  group time zone, so the line-up carries its own, as the spotlight and birthdays do) and
  `_handled_through`. Default Monday 12:00.
- **Once a week**: `CalendarBlueskyLineupPass` takes the latest time at or before now that the settings
  name, and claims it on the settings row in the same transaction as the post. The Monday of the week
  is the post's `external_key` under the existing unique index, so a restart, a second pass or a day
  changed within the week cannot make two. Saving the settings marks the times already past as dealt
  with: turning it on never posts for a past time. A time more than `PostRules.LateLimit` (1 h) past
  is skipped, not posted late.
- **Which dates** (`CalendarBlueskyLineup.DatesOf`): every live date starting in the next seven days
  from the pass's time of an event that is visible to Everyone with no role (`visibility = public`,
  no `VRChatRoleIds`; not `CalendarFeedWriter.IsPublic`, which also asks for VRChat's calendar), whatever
  places it goes to and whether or not the event's own Bluesky switch is on. A Discord-only event
  counts: the form always shows "Visible to" (changed 2026-10-14; it used to hide it unless VRChat or
  Google was on, which left a Discord-only event no way to be Everyone), and a new event starts as
  `group`. Members-only events and cancelled dates are never in it. A week with no dates gets no post.
- **Text**: "This week at <group name>", one `Mon 20:00 Title` line per date (24-hour, the line-up's
  zone), as many as fit in 300 graphemes, then `+N more`, and last the Google calendar's public page
  when that is set up and public (the link card); otherwise no link. No fact record is written when
  the post is made.
- **After it is made** the post is left alone: a date changed or cancelled later does not edit,
  delete or repost it.

### 4.2e Bluesky post numbers (added 2026-10-14)

Each Posted Bluesky destination shows its likes, reposts and replies on the Marketing list, beside its
Bluesky badge: a heart, a repost and a reply icon with a count each, and nothing before the first
count. Step 1 of 2; replies, mentions and quotes into the audit log and the Now page are step 2.

- **Where from**: `app.bsky.feed.getPosts` on the public AppView (`public.api.bsky.app`), no sign-in.
  The lexicon (`lexicons/app/bsky/feed/getPosts.json` in bluesky-social/atproto) takes `uris` with
  `maxLength: 25`; each `app.bsky.feed.defs#postView` has `likeCount`, `repostCount`, `replyCount` and
  `quoteCount`. Modbot keeps the first three. The call goes through `BlueskyClient` on the guarded
  HTTP client like every other Bluesky call (`BlueskyClient.PostCountsAsync`).
- **When**: `PostBlueskyCounts`, the last step but one of `PostBlueskyService`'s thirty-second pass. A
  destination in `posted` with `posted_at` within 30 days is counted when `counted_at` is null or 30
  minutes old; one call a pass asks for 25 at most, never-counted first, then the longest ago. An older
  post keeps its last numbers. A post missing from the answer (deleted on Bluesky) keeps its last
  numbers, and `counted_at` moves on so it is not asked for again at once.
- **A 429 is never retried.** The pass stops: `settings.bluesky_counts_stopped_until` (the reset time
  Bluesky gives, else 15 minutes, between 1 minute and 24 hours: `BlueskyErrors.StopUntil`) holds it. It
  is apart from `bluesky_stopped_until`, because the public API is another server from the account's
  own, and a limit on the numbers must not stop posting.
- **Rate limit: NOT MEASURED** (§4.3.4 of the foundation spec). No measurement for the public API's
  `getPosts` is in the spec's table, `.agent/research/`, `RateLimitOptions.cs` or the `libs/` clones.
  Placeholder: one call every 10 seconds (`PostBlueskyCounts.CallGap`, the one used for similar write
  lanes); the pass makes one call and the loop runs every 30 seconds, so it is not reached.
- **Health**: any failure writes `settings.bluesky_counts_error` and `_at`; the Posts card on Health
  shows "Bluesky · Post numbers · <words>" until a read goes through, which clears it.
- **API**: a Bluesky destination's `bluesky.counts` (`likes`, `reposts`, `replies`, `at`), null before
  the first count; `GET /api/posts/health` gains `countsError` and `countsErrorAt`.

### 4.2f Bluesky replies, mentions and quotes (added 2026-10-14)

New replies, mentions and quotes of the group's Bluesky account become audit log entries, and Now gets
a line "Bluesky replies and mentions" with a count that opens the audit log at those entries. Step 2 of
2; builds on the post numbers (§4.2e). Likes, reposts and follows are left out: too many to be useful.

- **Where from**: `app.bsky.notification.listNotifications` on the account's own server, which passes it
  on to the AppView (`BlueskyClient.MentionsAsync`). The lexicon (`lexicons/app/bsky/notification/
  listNotifications.json` in bluesky-social/atproto) takes `limit` (1 to 100), `reasons` (a list) and
  `cursor`; each notification has `uri`, `author` (`did`, `handle`, `displayName`), `reason`,
  `reasonSubject`, `record` (the author's post: `text`, and `reply.parent.uri` for a reply) and
  `indexedAt`. Modbot asks for the reasons `reply`, `mention` and `quote` only.
- **What Modbot keeps** (the user chose this, 2026-10-14): who wrote it (handle, name, DID), their text
  and a link to the post on bsky.app; for a reply, the Modbot post it answers when it is one Modbot sent
  (`postId`, `title`). The account's own posts are skipped. Fact types `modbot.bluesky.reply`,
  `.mention` and `.quote`, source Modbot, no actor, subject the author's post by its address, read with
  the moderation log, kept like the other entries. Each is written once.
- **When**: `PostBlueskyReplies`, in `PostBlueskyService`'s pass, at most every 3 minutes. The pages are
  read newest first until one reaches `settings.bluesky_replies_read_at` (the newest seen), at most
  three of a hundred, then written oldest first with the mark moving on after each. The first pass has
  no mark: it starts from then and writes nothing from before.
- **A 429 is never retried.** The pass stops until the time Bluesky gives
  (`settings.bluesky_replies_stopped_until`, `BlueskyErrors.StopUntil`), on its own marker apart from
  posting, so a limit on this read never holds up a post. Any other failure pauses the read for 5
  minutes.
- **Rate limit: NOT MEASURED** (§4.3.4 of the foundation spec). The limit on this call is not in the
  spec's table, `.agent/research/`, `RateLimitOptions.cs` or the `libs/` clones. Placeholder: one read
  every 3 minutes of at most 3 calls, one after the other (`PostBlueskyReplies.Every`, `MostPages`).
- **Health**: any failure writes `settings.bluesky_replies_error` and `_at`; the Posts card on Health
  shows "Bluesky · Replies and mentions · <words>" until a read goes through, which clears it. `GET
  /api/posts/health` gains `repliesError` and `repliesErrorAt`.
- **Sign in again**: reading needs the account's own sign-in. An app password already allows it. A
  Sign in with Bluesky made before this step lacks the permission, `rpc:app.bsky.notification.
  listNotifications?aud=did:web:api.bsky.app%23bsky_appview` (`BlueskyOAuth.RepliesScope`, now part of
  the narrow scope beside the pin permission). That is seen from the scope saved with the sign-in, with no
  call, and Health says "Sign in with Bluesky again to read replies and mentions." One new sign-in
  also covers the pin permission. There is no other screen for it.
- **Now**: the change kind `blueskyReplies` counts the three fact types; the line reads "Bluesky
  replies and mentions" and opens the audit log filtered to those types.

### 4.2g Bluesky profile page (added 2026-10-14)

A page under Integrations, beside VRChat and Discord, that looks like a Bluesky profile (banner, round
picture, name, `@handle`, followers, following and posts, bio) and has two tabs: Posts (what Modbot sent,
with the numbers of §4.2e) and Replies (the replies and mentions of §4.2f, read from the audit log). Edit
profile changes the name, bio, picture and banner on Bluesky. Step 1 built the server side, step 2 the
page. This section is the reasoning for the server side.

- **Reading**: `app.bsky.actor.getProfile` on the public AppView, no sign-in (`BlueskyClient.AccountProfileAsync`).
  It is the only place the three numbers are: the profile record on the account's own server holds the
  words and the pictures but no counts. The fields are those of `app.bsky.actor.defs#profileViewDetailed`
  (`lexicons/app/bsky/actor/defs.json` in bluesky-social/atproto). A missing number reads as unknown
  (null), never 0. The answer is kept in memory for 10 seconds, so a page opened again, or by two
  moderators, asks Bluesky once. After a save the page shows what was written at once, with the numbers last
  read, because the AppView is a moment behind the account's own server.
- **Saving is a read-modify-write of one record** (`app.bsky.actor.profile/self`). `putRecord` replaces
  the whole record, so writing only the four fields would wipe everything else on it: the pinned post
  (§4.2d's pin), the self-label that marks the account as automated, the date the account began, and any
  field Bluesky adds later. The save therefore reads the record, uploads each picture with `uploadBlob`,
  replaces the four fields on a copy (`BlueskyProfileRecord.Apply`, which leaves every other field exactly
  as read, unknown ones included), and writes it with `swapRecord` set to the content id it read. If somebody
  saved the profile on Bluesky meanwhile, Bluesky answers `InvalidSwap`, Modbot writes nothing and the page
  says "The profile was changed on Bluesky while saving. Try again." (409), so a person's edit is never
  written over. A record that is not there yet is made by the write. The calendar's pin uses the same
  read, change, write path and keeps these fields the same way.
- **Only four fields, and not the pin.** Name, bio, picture and banner are the ones the page edits. The pin
  belongs to "Pin the next event" in Settings → Bluesky; a profile save that touched it would fight that
  setting. A field the form does not send is kept; an empty text field clears it (a name or bio of only
  spaces too).
- **Bluesky's limits**, taken from the lexicon (`lexicons/app/bsky/actor/profile.json`): name 64 and bio
  256 graphemes (counted as a browser shows them, after trimming), picture and banner 1,000,000 bytes
  (`maxSize`) and PNG or JPEG only (`accept`). They are checked before Bluesky is asked anything: 400 for
  text over its limit, nothing sent, a picture of another type (found by its first bytes, not by what the
  browser called it) or an empty file; 413 for a picture over 1 MB. The page's browser makes copies under
  1 MB first, as it does for posts, so 413 is the server's backstop.
- **No sync with the VRChat group, for now** (user, 2026-10-14). The page edits the Bluesky profile only;
  the VRChat group's name, description and pictures are not touched, and the page does not offer to copy
  them either way.
- **Rate limits: NOT MEASURED** (§4.3.4 of the foundation spec). The limits on `getProfile` (public API),
  `uploadBlob` and `putRecord` are not in the spec's table, in `.agent/research/` or in
  `RateLimitOptions.cs`, which holds VRChat's lanes only; the `libs/` clones are not on this machine. So
  these calls have no lane in `RateLimitOptions`; they use stop markers and a gap instead. Placeholder: one
  read every 10 seconds and one save every 10 seconds (`BlueskyProfileService.CallGap`), the same as
  `PostBlueskyCounts.CallGap` (`PostBlueskyCounts.cs:64`) for a similar lane. A second save within 10
  seconds is refused with 429 and a few words, without asking Bluesky. A save is a person's click, so the
  gap is not reached in ordinary use.
- **A 429 is never retried.** A 429 on `uploadBlob` or `putRecord` stops the account's lane
  (`BlueskySession.StopAsync`, `settings.bluesky_stopped_until`) until the time Bluesky gives
  (`BlueskyErrors.StopUntil`), and the save answers 429 "Bluesky is limiting Modbot." Posting shares that
  lane, because both go to the account's own server, so a limit hit here also holds posts back, as it
  should. A 429 on the public `getProfile` stops only the reading
  (`settings.bluesky_profile_stopped_until`), the way the numbers and the replies have their own markers.
  The page then says Bluesky is limiting Modbot until the reset time and offers no retry.
- **Why `bluesky_profile_stopped_until` survives removing the account.** That limit is on Modbot's address
  at the public API, not on the account. If removing the account cleared it, removing and adding an account
  again would be a way round the limit, and the next read would go straight into another 429. Removing the
  account clears what belongs to it (the pin marker, the failed-save text) and keeps this one. A changed
  handle in Settings clears the failed-save text for the same reason as the pin marker: it was about the
  old account.
- **A failed save is not hidden.** Any failure writes `settings.bluesky_profile_error` and `_at`, shown on
  the page (`saveError`) and in the Posts card on Health (`GET /api/posts/health` gains `profileError` and
  `profileErrorAt`) until a save goes through, which clears both. A save refused for coming too soon is not
  a failure of Bluesky's and keeps nothing.
- **Who may read and change:**
  - the profile (`GET /api/bluesky/profile`): View analytics, because the numbers are the point of the
    page; it carries `canEdit`, true for Manage settings;
  - the Posts tab (`GET /api/bluesky/profile/posts`): View posts, the right the Marketing tab needs for
    the same rows;
  - the Replies tab: View audit log, because it is the audit log (the entries of §4.2f) and needs no
    endpoint of its own;
  - Edit profile (`PUT /api/bluesky/profile`): Manage settings, because it acts as the account whose
    sign-in Settings → Bluesky holds.
- **Audit**: one `SettingsChange("bluesky")` entry per save that changed something, listing only the
  fields that changed: `profileName`, `profileBio`, `profilePicture`, `profileBanner` (a picture by its
  content id, never its bytes). A save that changes nothing, or fails, writes nothing.
- **Posts tab**: the Posted Bluesky destinations whose `target` is the account's DID, newest first by
  `posted_at`, 20 to a page, each with the text that went out, its link and its numbers (none before the
  first count). Posts sent to an account since replaced are not listed.
- **Tests**: `BlueskyProfileRecordTests` (Core: what `Apply` keeps, and the limits) and
  `BlueskyProfileTests` (Api, against `FakeBluesky`, which gained the public `getProfile`, a profile record
  with unknown fields, and switches for a 429 on `getProfile`, `uploadBlob` and the profile write).

### 4.3 Edits and the version

Every change a person saves says which `version` it read. A change while a destination is `sending`
or `checking` is refused with "This post is being sent."; one saved after the claim fails its own
concurrency check the same way. A post that went out is edited on each site; one a site may already
have is settled by Try again first. Changing the whole post puts its failed (not maybe-sent)
destinations back to waiting.

### 4.4 After it went out

Edit and Delete on a site are one call each through `IDiscordPostActions`, made at once so the person
sees whether it worked, the bot's live session behind it. A message already gone counts as deleted.
What the site did is then written to the row by reading the post again (up to three times on a
version conflict) while the destination is still that message, and its fact is written whatever
happens; a row that became something else meanwhile answers 409 "This post changed. Try again.".

A channel must be one of the server in settings as the bot last listed it: "That channel is not in
the Discord server." otherwise.

## 5. The Marketing tab

### 5.1 Navigation and permissions

- Sidebar: **Marketing**, Community, after World lists, before Giveaways. `/marketing/scheduled`,
  `/marketing/sent`, `/marketing/drafts`, `/marketing/failed`; `/marketing` opens the first. `g q`.
  Palette words: posts, announcements, bluesky, social, schedule post.
- **See posts** (`ViewPosts`, bit 52): the page and every post. **Manage posts** (`ManagePosts`,
  bit 53): write, schedule, change, cancel, Post now, Try again, edit and delete on a site (decision
  2). Neither is in the built-in roles. **Manage group posts** stays the VRChat page's Posts tab
  (decision 17). Ticking a post on an event will need Manage calendar and Manage posts (step 4).
- Live: a person with See posts is sent `modbot.post.*` facts on the live stream, without the
  operational log they sit in, so the list redraws.

### 5.2 List

Four lists with counts; each row the time in the viewer's zone (the post's zone after it when
another), the title or first line, who wrote it, a badge per destination, the event's name when
linked, and the actions open to the post now. **Cancelled** chip. **New post**. A post with Keep
updated shows "Updated" and the time Modbot last edited it for a list, or "Keep updated" until it has.

Once a post has gone out, the title or first line is what the sites show: Edit on a site (§5.5)
writes that site's own title and text and leaves the post's alone, so when every site it is posted
on shows the same one, the row shows that; when they differ, the post's own.

### 5.3 Composer

A dialog in the event form's shape: Write · Preview, buttons pinned at the foot (Schedule, or Post
now when Now is picked; Save draft; Cancel).

- Title, Text, a counter per ticked site ("Discord 212 / 2000", UTF-16 units, red when over).
- Add event and What's on, under Text, shown when `canAddEvents` (Manage posts and See calendar).
  Add event: a picker of published events (`GET /api/posts/events`). What's on: This week (Monday to
  Sunday) · Next month · Next 30 days · Pick dates, counted in the post's zone, at most 62 days. Both
  call `POST /api/posts/event-text` and put the answer in the text. Nothing posts by itself.
  - **Marks.** The stored text holds `{{time 1792350000 Sun 18 Oct, 20:00 BST}}` for a date, and
    `{{event id}}...{{/event}}` or `{{whats-on 2026-10-01 to 2026-10-31 Europe/London}}...{{/whats-on}}`
    around a list. `PostEventText.ForSite` turns a date into `<t:unix:F>` for Discord (each reader's
    own zone) and into the words after the number for VRChat and Bluesky (the event's own zone), and
    drops the list marks. The senders, the preview and the counters all use it
    (web: `eventTextFor`), so the preview is what goes out. The text is stored with its marks.
  - **The marks are never shown (owner, 2026-10-12).** The composer does not put the stored text in
    one box. `splitEventLists` cuts it into the writer's words and the lists, `joinEventLists` puts
    it back, and the post's text stays the one source. A list is a card with the lines as VRChat
    reads them (name, time in the event's own zone, link) and a Remove button; the writer's words
    are boxes before, between and after the cards, and a new list goes in at the cursor. Counters,
    headline read the site's finished text, so no mark reaches any box or preview. Chosen over one
    box that shows clean text and converts back, because a typed change to a line cannot be matched
    to its mark once the writer rewrites it. The cost: a list's event names are not edited in place.
    Remove it and add it again.
  - **Own text keeps its marks.** Discord's "Own text" starts from the post's text, lists and all,
    and shows the lists as cards like the main box; the on-site Edit box does the same. What is
    stored in `text_override` is that text with its `{{…}}` marks, and the site is sent its finished
    form. Keep updated (§8) swaps the old list for the new one in `text_override` by its marks, as
    it does in the post's text. VRChat's "Own text" box starts from finished text and has no marks;
    so does an own text saved before this, and one a person typed: Keep updated finds the list in
    those by its finished words (`PostListUpdates.ForOwnText`).
  - **Keep updated** is a tick under Text, shown while the text holds at least one list. It is
    chosen when the post is written; the composer cannot be opened on a post that has gone out.
- Picture: Choose or a picture link (fetched through Modbot's picture-link guard), the calendar's
  crop box with 16:9 · 1:1 · As it is, uploaded to `POST /api/posts/picture`.
- Where it goes: chips, all off when the composer opens for a new post, every time. A site not set
  up shows Not set up and one switched off shows Off, linking to Settings. Discord: Channel, Mention
  role, Publish to followers (Announcement channels only), Own text with Reset. VRChat (step 2): Who
  sees it (Group / Everyone), Roles (from `GroupInfoSnapshot`, with Group), Notify members
  (unticked), Own title and Own text with Reset, and a "VRChat 212" counter with no limit (red only past Modbot's own 8000 ceiling); its chip
  shows "Needs a title" until there is one. No automatic members-only rule: the tick and the preview
  are the gate.
- When: Now or Later (date, time, time zone).
- No explanatory text; errors are sentences, all of them at once.

### 5.4 Preview

`POST /api/posts/preview` returns what each ticked site would be sent, from `PostTexts`, and what
would stop the post being scheduled. The browser draws Discord's message: the role in its colour,
the bold title, the text with links, the picture (the crop before it is uploaded); and VRChat's
group post: the title, who sees it, the picture only when VRChat will be sent one, the text.

### 5.5 Before and after

Before: Edit (whole post), Post now, Cancel post (confirm; waiting becomes skipped), Delete draft
(confirm), Duplicate (a new draft with every site unticked; decision 6, no repeat). After, per
destination: Open, Edit (title and text, Discord and VRChat), Delete (confirm "Delete this post on
Discord?", or on VRChat). Failed: the words, the missing VRChat permission when that is why, and
Try again.

### 5.6 Settings and Health

- Settings, Posts (Connections, Change settings): **Pause all posting** (decision 12: posts only,
  not the calendar's copies), **Discord posts** and **VRChat posts** (each on to start, old installs
  too; `vr_chat_posts_on` came with step 2). Bluesky's stays in its own topic and is mirrored here
  as **Bluesky posts** (step 3a): the same column, on only over a Check that passed.
  Audited as settings.
- Health, **Posts** card (See posts): Paused; sites posts wait on that are Off or Not set up;
  failures in the last 7 days, with the VRChat permission missing when that is why; posts looked
  for longer than 15 minutes.

### 5.7 API

All under `/api/posts`: list, one post, create, change, send-now, cancel, delete a draft, try-again,
edit and delete on a site, preview, picture, picture by id, picture-link, vrchat-picture (step 2),
health; and `/api/settings/posts`. The list carries the VRChat group's roles (`vrChatRoles`),
whether VRChat picture uploads are on, and `canAddEvents`. Two more, both needing Manage posts and
See calendar: `GET /events` (the next date of every published, not cancelled event, at most 100:
`id, title, startsAt, timeZone`) and `POST /event-text` (`{eventId}` or `{from, to, timeZone}`,
`yyyy-MM-dd`, at most 62 days, answering `{text, count}`; 400 `{error}` for a bad range or an event
that is not published). Published means scheduled, open or finished; drafts, cancelled and deleted
events and dates cancelled on their own are left out. A list lives in the post's text; the request takes `keepUpdated` and the post carries `keepUpdated` and `listsUpdatedAt` (§2.1). The calendar's event read gains `posts` in step 4.

## 6. Facts

Subject: the post id (Modbot platform). Actor: the person, or none for a send, with `scheduledBy`.
Operational category, moderation retention (kept).

| Fact | Data |
|---|---|
| `modbot.post.create` | the post: title, text, picture, status, `sendAt`, zone, event, destinations and options |
| `modbot.post.change` | title, `changed` (each field's `old` and `new`); `postNow` or `tryAgain` for those |
| `modbot.post.cancel` | title; `deleted` for a draft deleted |
| `modbot.post.send` | network, channel or `groupId`, link, external id, `sentText` (and `sentTitle` for VRChat), `adopted`, `scheduledBy` |
| `modbot.post.fail` | network, channel or `groupId`, the words, `missingPermission` for VRChat |
| `modbot.post.edit` | network, text before and after |
| `modbot.post.remove` | network, by whom, link |
| `modbot.post.picture.upload` | the VRChat file id, the picture, size and type; the subject is the kept picture (step 2) |

## 7. What leaves the server

| Site | Sent | Seen by |
|---|---|---|
| Discord | title, text, picture file, one role mention | the channel's readers; followers' servers if published |
| VRChat | title, text, picture (uploaded to Modbot's VRChat account, only while uploads are on), roles, visibility, notify | group members (or the roles picked), or everyone on vrchat.com |
| Bluesky (step 3a) | the handle to Bluesky's public API, the DID to plc.directory, the app password and session to the account's server; a post's text (its own, or title and text) and, with a link, a card with the title, the link and a small copy of the picture | public, and permanent once copied |
| Bluesky post numbers | the addresses of posts sent in the last 30 days (25 a request) to Bluesky's public API, no sign-in | nobody; the answer is the counts |
| Bluesky weekly line-up | the group's name, the title and time of each public date in the next seven days and the Google calendar's public page, to the account's server | everyone: public on Bluesky |
| Bluesky sign-in (step 3b) | to the sign-in server the account's server names: Modbot's client id (its public address), the handle as a hint, PKCE, signed client assertions and DPoP proofs; that server reads the client document (name, addresses, the public half of Modbot's key) | the sign-in server |

Never sent: member names, user names or ids, counts of people, moderation data. Operator switches:
the per-post ticks (all unticked to start), the per-site switches, Pause all posting, VRChat picture
uploads, removing the Bluesky account.

## 8. Later steps

- **Step 2, VRChat group posts**: built, §4.2b. The report's "page 1 of `GetGroupPosts`" became
  pages until the whole window was read (at most five of 20), the same discipline as the Discord
  look, so a post VRChat made late, or a busy group, can never be missed and then sent again.
- **Step 3, Bluesky**: app password first (3a, built, §4.2c), OAuth for installs with a public
  address (3b, decision 15, built, §4.2c); a fixed record key with `swapRecord: null`; Cancelled as a reply under
  Announced (decision 7, with step 4's event kinds); Check shows whether the account is marked
  automated (decision 10).
- **Keep updated (step 2 of the event lists)**: built (2026-10-12). A per-post choice (`post.keep_updated`).
  Off: each post stands alone. On: Modbot edits the post it sent when an event in the list's range
  is published, changed or cancelled. `PostEventText.ListsIn(text)` finds each list with the range or
  event id its mark holds; only the list is written again and the words around it stay. Discord and
  VRChat edit, Bluesky cannot and keeps its first version; edits use the existing VRChat posts lane
  and never ping again.
  - **Looks, not listens.** The calendar is written from many places and none says "an event
    changed", so `PostListService` runs `PostListUpdater` every two minutes: for each scheduled post
    with Keep updated and a Discord or VRChat destination that is posted, `PostListUpdates.ChangesAsync`
    builds each list again (a What's on over its range; an Add event for the event's next date) and
    compares it with the list in the post's text. Nothing differs, nothing is asked of any site.
  - **Which words an edit changes.** A site is not sent the marks, so the old list as that site was
    sent it (`PostEventText.ForSite` of the old list) is found in the destination's `sent_text` and
    swapped for the new one (`PostListUpdates.ForSite`), then the edit goes through
    `IDiscordPostActions.EditAsync` (Discord: text only, pings nobody) or `IVRChatPostActions.EditAsync`
    (the `groups.posts.write` lane, notifies nobody). A list a person changed by hand on a site is not
    found and stays as it is there; the other site is still updated.
  - **When it stops.** Pause all posting stops every edit, and so does a site's own switch
    (`discord_posts_on`, `vr_chat_posts_on`) being off (changed 2026-10-12: the user asked for the
    per-site switches to be obeyed, so an edit is treated as a post on that site). A site that is
    off is handled like one that turned the edit away: left as it is, the post's own text keeps the
    old list, and it is edited once the switch is back on. A What's on list is left alone once its
    last day has passed; an Add event list once the date it shows has started; an event that is
    cancelled, deleted or back to a draft turns its list into "Nothing is planned yet.".
  - **Once a window.** A post in which a change was found is not looked at again for five minutes
    (`PostListUpdater.Window`, held in memory by `PostListWindow`; after a restart a post is looked at
    again at once, which edits it only if its lists read differently), so a burst of calendar edits
    makes one edit. A site that turns an edit away (a VRChat limit, the bot off, a refusal) is not asked
    again in that pass, and nothing is retried inside the window: a 429 is never retried.
  - **The row.** After a site took the edit its `sent_text` follows (found by finished words), and so
    does `text_override` when it held the list (found by its marks, or by finished words when it holds
    none), `post.lists_updated_at` is set and `version` raised, with the same re-read on a conflict as
    §4.4. The post's own text gets the new lists only once every site that needed the edit has taken it
    (a message gone from Discord counts: its row is marked deleted), so a site turned away is found
    again with the old list still to look for. Each edit writes a `modbot.post.edit` fact with no
    actor and `automatic: true`.
  - **Not built**: ticking Keep updated on a post that already went out (the composer cannot be opened
    on one); Bluesky never edits.
- **Step 4, event posts**: `post_plan` and `post_texts` on the event; `CalendarPosts.Plan` (Announced
  once, Reminder an hour before each date (decision 11) and skipped past the start, We're live on the
  shared first-join check, Cancelled only where Announced posted); a planner step in
  `CalendarService`; the first-join posts and the cancel line move onto posts, the cancel line with
  `remove_at`; Announced texts editable per site (decision 8); the event's picture (decision 9).
  - **Changed 2026-10-14 for Bluesky:** a calendar event with Bluesky on no longer uses
    Announced, Reminder or Cancelled. It makes one post per date, kind `event_date`, with
    `event_id` and `date_starts_at` set, sent a chosen time before the date (1 hour, 1 day, 3 days
    or 1 week) by `CalendarBlueskyPlanner`. A change to what the post says deletes it on Bluesky
    and posts it again under a new key; a cancelled date, a cancelled or deleted event, or Bluesky
    turned off deletes it and posts none. An event made or changed inside its lead time, before the
    date starts, is posted at once, with `send_at` set to now so the sender's late rule does not
    refuse it. The other sites keep the plan above.
  - **Changed 2026-12-31, an announcement, a reminder and a Cancelled post for Bluesky** (plan
    `.agent/plans/2026-12-31-bluesky-announce-and-reminder.md`): `event_date` stays the reminder, now
    with a lead line (Starting now, Starting soon or Reminder) and the choice At the start (0) beside 1
    hour, 1 day, 3 days and 1 week; the default is 1 hour (was 1 day). New kind `announced`
    ("Coming soon"), made about a minute after the event is live when `calendar_event.bluesky_announce`
    is on, for the next date (a series: the next date once the one before has ended); skipped with
    "Too close to the start." when the date's reminder goes within 3 hours. `bluesky_announce` is false
    for events that already had Bluesky on, so they keep one post. Kind `cancelled` ("Cancelled", the
    title, the planned time, the link; no description, world, tags or pictures) is made for each
    cancelled date not yet started whose announcement or reminder had gone out, once those are
    deleted, whether Announce is on or off (changed 2026-12-31: an event with Announce off still
    gets one when a reminder went out); a delete, or Bluesky off, makes none, and turning Announce
    off is not a cancel. A word, picture or time change deletes
    an announcement or reminder that went out and posts it again. A new announcement or Cancelled
    post waits while posts sent in the last hour plus waiting are 7 or more. The pin is the next
    date's reminder, else its announcement; the first-join reply goes under the reminder, else the
    announcement. An at-start reminder more than 15 minutes late is not sent.
  - **Added 2026-10-14, the "We're live" reply:** an event with `announce_first_join_on_bluesky`
    gets one reply under a date's post when the first person is in the instance.
    `CalendarBlueskyFirstJoin` (run in the Bluesky loop before the sender) makes an ordinary post,
    kind `live`, `event_id` and `date_starts_at` as the date's, whose Bluesky destination has
    `reply_to_id` set to the date post's destination; the sender sends it like any post, with
    `reply` root and parent both the date post's address and content id (read at send time; a
    parent no longer Posted fails the reply). The unique index on `(event_id, kind, date_starts_at)`
    keeps it to one. `calendar_opening.first_join_bluesky_posted_at` is written first; a date with
    no Posted date post leaves `first_join_bluesky_post_error` and no reply (a date post still
    waiting or checking makes the pass wait); a refused reply's error is copied to the opening.
    Text: "We're live in <world>." and a link, the instance's join link when Who can join is
    Anyone, else the group page. Nothing is made while Posting is off or posting is paused.
  - **Added 2026-10-14, Pin the next event:** `settings.bluesky_pin_next_event` (Settings → Bluesky,
    audited). `CalendarBlueskyPin` runs in the Bluesky loop after the sender. Target: of the
    Posted event-date posts on the account (date started within 7 days) the one with the earliest
    date that has not ended (the date as `CalendarRepeat.StartingAt` has it, so a moved date counts
    by its new end; deleted or not-live events and posts without a content id are skipped), or none.
    Target equal to `bluesky_pinned_uri` asks Bluesky nothing; after a look that changed nothing or
    failed, `bluesky_pin_checked_at` holds the next look off for 15 minutes (the placeholder for a
    rate limit nobody measured for `getRecord`/`putRecord` on the profile; NOT MEASURED).
    Otherwise the profile record is read; a pinned post that is not one Modbot recorded
    (`post_destination.external_id`) or `bluesky_pinned_uri` is a hand pin and is left alone (user
    answer A). Else the record is written back whole with only `pinnedPost` changed (`strongRef`
    uri and cid, or removed), `putRecord` with `swapRecord` set to the cid read, so a profile saved
    meanwhile answers `InvalidSwap` and is read again later. 429 stops the lane (`StopAsync`), an
    ended token is expired once. Facts `modbot.post.pin` and `modbot.post.unpin` (operational,
    subject the post). Turning the switch off leaves the pin; changing the account forgets the
    pinned address.
- **Live posts (2026-10-13)**: a "We're live" VRChat group post for a group instance, made by
  `LivePostPass` (a pass every 30 seconds, `LivePostService`) once the group instance poll counts
  somebody in it. Kind `instance_live`, `external_key` the instance's id, so the unique index above
  makes it once per instance across passes, restarts and copies; only a unique violation on that
  index is read as "already made", any other save error is thrown.
  - **Setting** (Settings, Posts, Live posts; `LivePostScope`, `LivePostAuto`, `LivePostFrom` on
    `settings`): *Off* (the start), *Calendar events* (an instance Modbot opened for an event, or one
    in the world of an event that is on, from an hour before its date), *Any group instance*, or
    *Opened from Modbot* (a calendar opening or Open now). Turning it on from off sets
    `LivePostFrom`; only instances first seen after that, and no more than two hours ago, get a post.
  - **Draft or auto**: by default the post is a draft in Marketing (VRChat group place, notify off,
    text "{name} has started." and the join link). With *Post without a draft* it is scheduled to go
    at once and nobody is told.
  - **Who is told** (draft only): one `modbot.live-post.draft` notification through `INotifier`,
    with a link to `/marketing/drafts?post=<id>` (and the public address in the message when set).
    The audience is the event's invite host, else the person who pressed Open now, if they can
    manage posts; otherwise everyone who holds Manage posts, by their own notification preferences.
  - **The per-event box stays**: an event with *Announce in VRChat when the first person joins*
    keeps posting through `CalendarFirstJoinVRChatPost`, unchanged; the pass skips an instance Modbot
    opened for such an event so it is not said twice.

## 9. Not checked

- How Discord counts its 2000 characters (UTF-16 here, which never says a message fits when it does
  not); the crosspost limit; whether an edit of a published message reaches followers' copies.
- Discord.Net's own default retry mode in 3.20.1. `AlwaysFail` is set explicitly on post sends and
  publishes, so the answer does not change what Modbot does.
- VRChat: whether `groups.posts.write`'s one
  call in 10 seconds is right; whether a post create can answer 500 and still post (assumed, as the
  calendar's did); whether a gallery-tagged upload is taken as a post's `imageId`; the address shape
  of the group's posts page used for Open (`vrchat.com/home/group/{id}/posts`); that `GetGroupPosts`
  lists newest first (the Posts tab and the look both rely on it); and whether Modbot's account sees
  a post limited to roles it does not hold when it reads the list.
- Everything the report lists as not checked for Bluesky.
- Bluesky sign-in (3b): whether bsky.social takes the narrow scopes (`repo:…?action=create&…`,
  `blob:image/*`) or only `transition:generic`; how long its access tokens last (`expires_in` is
  read; five minutes when absent); whether it always sends a new `DPoP-Nonce` (a response without one
  is not refused); and whether `getSession` answers a narrow-scope token (the reference server's
  allows any scope). None of it was tried against Bluesky: only against a scripted sign-in server.

## 10. Decisions (owner, 2026-10-03; every one the recommended answer)

1. One posting system for events and Marketing.
2. New See posts and Manage posts; an event post tick needs Manage calendar and Manage posts.
3. Discord: written before sending, then look in the channel and adopt; `enforce_nonce` later.
4. VRChat: look two minutes after an unclear answer, adopt a match, else Failed with Try again.
5. Late posts go up to an hour late, then Failed with Post now.
6. No repeat; Duplicate instead.
7. Bluesky: Cancelled as a reply under the announcement.
8. Event post texts: Announced only, per destination.
9. Event post picture: the event's Discord picture, else the world's, else none.
10. Bluesky Check shows whether the account is marked automated.
11. Event reminder: an hour before.
12. Pause all posting stops posts only.
13. The browser's zone with a picker; an event's posts use the event's zone.
14. VRChat post pictures only while VRChat picture uploads are on.
15. Bluesky app password first, OAuth as its own step.
16. One Discord channel per post.
17. The VRChat page's Posts tab stays.

Added by the owner: no automatic members-only rule; every destination is a per-post tick, unticked
when the composer opens, and the preview is the gate.
