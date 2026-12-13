# Launch posts

Ready to paste. Each fits in one Discord message (under 2,000 characters). Attach the images named
above each post, in that order. The images are in `out/`; rebuild them with
`python explore/design/render.py`.

Post these when v1 is released, not before: they say "v1 is out".

---

## VRChat API Discord (the main post)

Attach: `launch-wide.png`, `dev-wide.png`

```
**Modbot v1: the last damned group management tool you'll ever need.**

Modbot is open-source moderation, analytics and a Discord bot for one VRChat group. You host it yourself: one container and a PostgreSQL database.

**What it does**
• **Case files** for every ban: reasons, notes, screenshots and clips, plus who else was in the instance
• **Live instances**: who is in each one right now, and a card in Discord that keeps itself up to date
• **A full audit log** from VRChat, Discord and your staff's own PCs, kept for as long as you want
• **Discord bot**: role and ban sync, account linking, a join gate, tickets, role menus
• **Companion** for Windows that reads VRChat's log and shows your group in a SteamVR overlay
• **Stats** on growth, activity, regulars, worlds and your team
• **AI if you want it**, with a provider you choose. Nothing goes to it until you connect one.

**For this channel**
• One VRChat client behind one gate. A 429 is a full stop: never retried, never hammered.
• Every endpoint has its own rate lane, cautious where VRChat hasn't said.
• Modbot's own API: OpenAPI, scoped keys, WebSocket, long polling, signed webhooks and an MCP server.

AGPL-3.0, .NET 10, Docker or one click on Railway.

Site: <https://modbot.co>
Docs: <https://docs.modbot.co>
Code: <https://github.com/Modbot/Modbot>

Not affiliated with VRChat Inc. Feedback and bug reports very welcome.
```

---

## Short version (for a server's #showcase or #self-promo)

Attach: `launch-wide.png`

```
**Modbot v1 is out.** The last damned group management tool you'll ever need.

Case files for every ban, live instances, a full audit log, a Discord bot and a SteamVR overlay for your VRChat group. Open source, on your own server.

<https://modbot.co> · <https://github.com/Modbot/Modbot>
```

---

## Feature series (one a day after launch)

Each with its poster from `out/`.

| Day | Image | Text |
|---|---|---|
| 1 | `poster-1-case-files.png` | **Every ban gets a case file.** Pick the reasons, write what happened, attach screenshots and clips. Modbot adds who else was in the instance. <https://docs.modbot.co/moderation/case-files> |
| 2 | `poster-2-live.png` | **Every instance, as it happens.** See every instance your group has open, and let the bot keep a card in Discord up to date. <https://docs.modbot.co/moderation/live> |
| 3 | `poster-3-headset.png` | **Your group, in your headset.** The companion shows who comes and goes in SteamVR, with flags and heads-ups from other staff. <https://docs.modbot.co/companion/overlay> |
| 4 | `poster-4-stats.png` | **Know your busiest night.** Growth, activity, regulars, worlds and your team. <https://docs.modbot.co/analytics> |
| 5 | `poster-5-discord.png` | **Your Discord, wired to your group.** Role and ban sync, account linking, a join gate, tickets and role menus. <https://docs.modbot.co/discord> |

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
