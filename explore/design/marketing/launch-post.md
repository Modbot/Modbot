# Beta posts

Ready to paste. Each fits in one Discord message (under 2,000 characters). Attach the images named
above each post, in that order. The images are in `out/`; rebuild them with
`python explore/design/render.py`. `python explore/design/marketing/post_preview.py` draws every
post the way Discord shows it, in `launch-post.html`.

Modbot is in beta: these posts look for groups to try it. Post the group-owner ones first; the
VRChat API Discord one waits until the questions under "Before posting in the VRChat API Discord"
have answers.

---

## Group owners and mods (the main post)

Attach: `launch-wide.png`

```
# Run your VRChat Groups and other Platforms from one Place
Modbot is THE Community Operations Platform, and it's looking for beta testers.

### What does it cost?
• **Free**: Modbot costs nothing. You only pay for the server you run it on
• **Open source**: AGPL-3.0, all the code on GitHub
• **Easy self-hosting**: one-action setup on Railway or Docker. Your data stays yours

### What does it do?
• **Catch crashers**: instance suddenly empties? See who joined or switched avatar right before. Problem avatar warnings too
• **Case files**: reasons, notes, screenshots and clips for every mod action
• **Live instances**: who's in each one, right now. Live card in Discord
• **Moderate from Discord**: look up, kick, ban, answer join requests
• **Companion app**: your Group in your headset. Say "Modbot, clip that"
• **Post everywhere at once**: one post for Discord, your Group and Bluesky. Events too
• **Discord bot**: role and ban sync, account linking, join gate, tickets, role menus, AutoMod
• **Supporter roles**: Ko-fi and Patreon supporters get roles in Discord and your Group
• **Full audit log**: VRChat, Discord and your staff's PCs
• **Bring your old records**: import bans, notes and warnings
• **And more**: automatic roles, join requests, stats
• **AI only if you want it**: off until you connect your own provider

### Want to try it?
• Site: <https://modbot.co>
• Discord: <https://discord.gg/24Tamh8zJh>
• Code: <https://github.com/Modbot/Modbot>
• Docs: <https://docs.modbot.co>

Not affiliated with VRChat Inc.
```

---

## Short version (for a server's #showcase or #self-promo)

Attach: `launch-wide.png`

```
# Run your VRChat Groups and other Platforms from one Place
**Free, open source, self-hosted.** Modbot is in beta: crash warnings, case files for every ban, live instances, a full audit log, a Discord bot and a SteamVR overlay for your VRChat Group.

Join the beta: <https://discord.gg/24Tamh8zJh>
<https://modbot.co> · <https://github.com/Modbot/Modbot>
```

---

## VRChat API Discord (developers; post later)

Attach: `launch-wide.png`, `dev-wide.png`

```
# Modbot: an open-source tool for running a VRChat Group
In beta, and looking for Groups and developers to try it. Moderation, analytics, a Discord bot and a SteamVR overlay for one VRChat Group, on your own server.

**How it treats VRChat's API**
• One VRChat client behind one gate. A 429 is a full stop: never retried, never hammered.
• Every endpoint has its own rate lane, cautious where VRChat hasn't said.

**Modbot's own API**
OpenAPI, scoped keys, WebSocket, long polling, signed webhooks and an MCP server.

AGPL-3.0, .NET 10, Docker or one click on Railway.

Site: <https://modbot.co>
Docs: <https://docs.modbot.co>
Code: <https://github.com/Modbot/Modbot>
Discord: <https://discord.gg/24Tamh8zJh>

Not affiliated with VRChat Inc. Feedback and bug reports very welcome.
```

---

## Feature series (one a day after the main post)

Each with its poster from `out/`.

| Day | Image | Text |
|---|---|---|
| 1 | `poster-1-case-files.png` | **Every ban gets a case file.** Pick the reasons, write what happened, attach screenshots and clips. Modbot adds who else was in the instance. <https://docs.modbot.co/moderation/case-files> |
| 2 | `poster-2-live.png` | **Every instance, as it happens.** See every instance your Group has open, and let the bot keep a card in Discord up to date. <https://docs.modbot.co/moderation/live> |
| 3 | `poster-3-headset.png` | **Your Group, in your headset.** The companion app shows who comes and goes in SteamVR, with flags and heads-ups from other staff. <https://docs.modbot.co/companion/overlay> |
| 4 | `poster-4-stats.png` | **Know your busiest night.** Growth, activity, regulars, worlds and your team. <https://docs.modbot.co/analytics> |
| 5 | `poster-5-discord.png` | **Your Discord, wired to your Group.** Role and ban sync, account linking, a join gate, tickets and role menus. <https://docs.modbot.co/discord> |

## Before posting in the VRChat API Discord

That channel reads VRChat's API rules closely. `.agent/research/2026-12-vrchat-api-rules-check.md`
marks the 429 stop, pacing, caching, random sync offsets and the User-Agent as fine, and those are
the only API claims the post and `dev-wide.png` make. It marks three things **unclear**: the setup
wizard keeping the Modbot account's sign-in (R3), the VRChat proxy's service-account mode (R2, R6),
and member pictures going into the group gallery (R2). Expect questions on those. Have an answer
ready, or decide on them, before posting.

## Where the words come from

Every claim above is a feature with a docs page. The headline is the only line allowed an edge
(brand kit §04). Before posting, check that the doc links still resolve and that nothing in the
list has moved to `docs/content/docs/not-built-yet.mdx`.
