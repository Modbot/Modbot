# VRChat limits nobody has measured

Every request class in `src/Modbot.VRChat/RateLimiting/RateLimitOptions.cs` marked `NOT MEASURED`, with the
placeholder it runs at today. The placeholder is the class's `HardMaxPerSecond`: Modbot never sends faster than
this, and the settings page can only lower it. Nothing here was measured; no test traffic was sent to VRChat to
write this note, and no limit was changed.

Measuring each one on a real group is a separate step for the owner (spec 4.3.4). When one is measured, change
its number in `RateLimitOptions.cs`, drop the `NOT MEASURED` words from its comment, and delete its row here.

The Health page shows each lane's waiting count and whether it has stopped (`VRChat request lanes`), which is
where a placeholder that is too low shows up as a growing wait.

## Marked `NOT MEASURED`

| Class | Lane | What it covers | Placeholder | Backstop | Per group |
|---|---|---|---|---|---|
| `groups.moderate` | `groups.moderate` | Group kick, ban and unban | 1 per 2 s | `interactive` | yes |
| `groups.requests` | `groups.requests` | Read the join requests, `GET /groups/{groupId}/requests` | 0.2 per s (1 per 5 s) | `interactive` | yes |
| `groups.requests.answer` | `groups.requests.answer` | Approve or reject one join request, `PUT /groups/{groupId}/requests/{userId}` | 1 per 2 s | `interactive` | yes |
| `groups.edit` | `groups.edit` | Change the group's own page, `PUT /groups/{groupId}` | 1 per 10 s | `global` | yes |
| `instances.announce` | `instances.announce` | Message to everyone in a group instance, `POST /instances/{location}/announce` | 1 per 10 s | `global` | yes |
| `groups.posts` | `groups.posts` | Read the group's posts, `GET /groups/{groupId}/posts` | 0.2 per s (1 per 5 s) | `interactive` | yes |
| `groups.posts.write` | `groups.posts.write` | Create, change and delete a post | 1 per 10 s | `global` | yes |
| `groups.roles` | `groups.roles` | Read the roles, `GET /groups/{groupId}/roles` | 0.2 per s (1 per 5 s) | `interactive` | yes |
| `groups.invites.read` | `groups.invites.read` | Read the invites, `GET /groups/{groupId}/invites` | 0.2 per s (1 per 5 s) | `interactive` | yes |
| `groups.gallery` | `groups.gallery` | Read a gallery, `GET /groups/{groupId}/galleries/{galleryId}` | 0.2 per s (1 per 5 s) | `interactive` | yes |
| `groups.roles.write` | `groups.roles.write` | Create, change and delete a role | 1 per 10 s | `global` | yes |
| `groups.invites.cancel` | `groups.invites.cancel` | Cancel an invite | 1 per 10 s | `global` | yes |
| `groups.gallery.write` | `groups.gallery.write` | Remove a gallery image | 1 per 10 s | `global` | yes |
| `worlds.search` | `worlds.search` | Search public worlds by name, `GET /worlds?search=` | 1 per 10 s | `interactive` | no |
| `avatars.read` | `avatars.read` | Read one avatar, `GET /avatars/{avatarId}` | 1 per 10 s | `interactive` | no |
| `calendar.write` | `calendar` | Create, change and delete a calendar event | 1 per 60 s | `global` | yes |
| `calendar.read` | `calendar.read` | Read the calendar | 1 per 10 s | `global` | yes |
| `files.upload` | `files.upload` | Upload a picture, `POST /file/image` | 1 per 60 s | `global` | no |
| `auth.verify` | `auth` (shared with the `auth` class) | Check the saved session, Verify Auth Token | 1 per 10 s | none | no |

Where the placeholder came from, as the comments in the file give it:

- `groups.moderate`, `groups.requests.answer`: the owner's deliberately low starting rate.
- `groups.requests`, `groups.posts`, `groups.roles`, `groups.invites.read`, `groups.gallery`: `groups.read`'s
  0.2 per second, the conservative reading spec 4.3.4.1 gives an unmeasured endpoint that returns group data.
- `groups.edit`, `groups.posts.write`, `groups.roles.write`, `groups.invites.cancel`, `groups.gallery.write`,
  `instances.announce`, `worlds.search`, `avatars.read`: one per ten seconds, a guess meant to be too low.
  `instances.announce` was approved by the user on 2026-10-03.
- `calendar.write`, `calendar.read`: the owner asked for "a very lax rate limit by default" until the real
  number is known.
- `files.upload`: `calendar.write`'s one a minute, because the only upload is a calendar event's picture.
- `auth.verify`: the owner gave no limit; it is asked at start-up and after a 401 and nowhere else.

## Guessed but not marked `NOT MEASURED`

The file's comments call these a guess or unmeasured without using the marker. Listed so they are not forgotten.

| Class | Lane | Placeholder | Where it says so |
|---|---|---|---|
| `users.groups` | `users.groups` | 0.2 per s, burst of 2 | "Unmeasured (spec 4.3.4)", the most conservative plausible neighbour |
| `proxy` | `proxy` | 0.3 per s | the bottom of spec 4.3.4's provisional range |
| `proxy.passthrough` | `proxy.passthrough` | 1 per 2 s | "a guess, kept low". Removed 2026-12-06 with the proxy's own-session mode |

## Not VRChat lanes

These say `NOT MEASURED` in code but are not VRChat requests, so they are not in the tables above.

- `Modbot.Api/Features/BlueskyProfile/BlueskyProfileService.cs`, `Features/Posts/PostBlueskyCounts.cs`,
  `Features/Posts/PostBlueskyReplies.cs`: Bluesky's public API.
- `Modbot.Api/Features/DiscordGate/CaptchaPageLimit.cs`: Modbot's own captcha page.
- `Modbot.Discord/Gate/JoinGateState.cs`: Discord direct messages.
- `Modbot.Core/Files/VideoFormats.cs`: a video format check, not a rate.
