<div align="center">

<img src="docs/public/icon-512.png" alt="" width="104" height="104">

# Modbot

The open moderation & analytics engine for VRChat & Discord.

Modbot records why each person was banned and who was in the instance at the time. It keeps that
record for as long as you want, in one container and one PostgreSQL database on a server you control.

[![Licence AGPL-3.0](https://img.shields.io/badge/licence-AGPL--3.0-5b4bd6?style=for-the-badge)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-5b4bd6?style=for-the-badge)](global.json)
[![Self-hosted](https://img.shields.io/badge/self--hosted-Docker%20%2B%20PostgreSQL-5b4bd6?style=for-the-badge)](docker-compose.yml)
[![Docs](https://img.shields.io/badge/docs-read-5b4bd6?style=for-the-badge)](docs/content/docs/index.mdx)

[![Deploy on Railway](https://railway.com/button.svg)](https://railway.com/deploy/modbot)

</div>

---

## What it is

Modbot is moderation, analytics and automation for one VRChat group, and you host it yourself. It
keeps a copy of what VRChat's API tells it about your group, records the history VRChat throws away,
and gives your staff tools VRChat does not have. One Modbot looks after one group.

<div align="center">

<img src="assets/live.png" alt="The Live page: every open group instance, with who is inside each one" width="880">

<img src="assets/person-popup.png" alt="A person opened over the page, showing everything recorded about them" width="620">

<img src="assets/audit-log.png" alt="The audit log: every event from VRChat next to everything that happened inside Modbot" width="880">

<img src="assets/stats.png" alt="The Stats page's Activity tab: people in the group's instances over time, and the hours of the week the community is busiest" width="880">

<img src="assets/discord-members.png" alt="Discord members, with their VRChat account linked where one is" width="880">

<sub>Screenshots from Modbot's own demo mode. The group, the people and the history are made up.</sub>

</div>

## What it does

**Moderation**

- **Live**: every instance your group has open, how full it is, and who arrived last.
- **People, members and bans**: everyone Modbot has seen, searchable and sortable, which VRChat's own
  lists are not.
- **Case files**: why someone was banned, by whom, written up, with screenshots and clips attached.
- **Audit log**: every event from VRChat next to everything that happened inside Modbot, filterable.
- **Popups**: open a person, a world or an instance on top of the page you are on. They stack, and
  the stack is part of the address, so a link opens the same view.
- **AutoMod and flags**: rules over VRChat profiles and Discord messages that flag a person for a
  moderator to look at, with warnings for problem avatars and possible crashes.
- **Reports, appeals and reviews**: members report people, staff record each appeal against a ban,
  and moderators get a second look at repeat offenders and actions that stand out.
- **Calendar**: plan an event once and publish it to VRChat's group calendar, Discord, Google
  Calendar, Bluesky and the Twitch schedule, and open the instance on time.
- **Posts, giveaways, lists and points**: posts written ahead of time, giveaways, saved lists of
  people, and points for coming to events.

**Discord**

- A card per open instance, updated as people come and go, with a Join button.
- Bans, kicks, joins, role changes and case files sent to the channels you choose.
- `/lookup` a person and `/recent` actions, ban and kick from Discord, with the same permissions as
  the web app.
- Members link their Discord and VRChat accounts, and roles and bans are kept in step.
- A join gate, welcome steps, role menus, tickets, votes, birthdays and a message log.

**The companion**

- Reports who arrives and leaves your group's instances, read from VRChat's own log.
- A SteamVR overlay and a desktop overlay that list the instance and warn you when someone with a
  record walks in.
- Clips of what happened, heads-ups for other staff, voice commands, and questions to AI Chat by
  voice.

**Analytics**

- **Stats**: growth, activity, moderation and regulars, for the group and the Discord server.
- **VRChat and Discord pages**: the group's profile, posts, gallery, invites and roles, and the
  server's members, roles, channels and invites.
- **Instances and worlds**: where your people spend their time, and your busiest hours.

**AI, if you want it**

- Connect a provider of your choice. Nothing is sent anywhere until you do.
- Chat that looks things up with the asker's own permissions and never takes an action.
- AI rules in AutoMod, with a moderator reviewing every flag.
- Scheduled insights, unusual activity alerts, limits on calls and spend, and every call's usage
  recorded by feature.

**Your team and your own tools**

- Staff sign in as themselves, after proving their VRChat account with a code in their bio.
- Administrator, Moderator and Viewer, or your own roles built from Modbot's permissions.
- API keys that carry a person's permissions, every new event over a WebSocket, and webhooks.
- Light and dark themes, and a Headset layout for using the web app from inside VR.
- Twitch, Ko-fi and Patreon.

Work that is designed but not built yet is listed in
[Not built yet](docs/content/docs/not-built-yet.mdx).

## Get started

Modbot is one container and one PostgreSQL database. With Docker, from the repository root:

```bash
cp .env.example .env          # set POSTGRES_PASSWORD and SEQ_ADMIN_PASSWORD
docker compose up -d --build
```

Every release is also published as an image, `ghcr.io/modbot/modbot`, for running it without
the repository. See [Docker](docs/content/docs/self-hosting/docker.mdx).

Open <http://localhost:8080>. The setup wizard opens on first visit and walks you through your
administrator account, a VRChat account, and the group to manage. Its first step asks for the
setup code Modbot prints to its log: `docker compose logs modbot | grep "Setup code"`.

On any other host, Modbot needs one environment variable, `DATABASE_URL`. `PORT` is optional and
defaults to 8080. Everything else is set up in your browser and stored in the database: no Redis,
no search server, no message broker, no hosted auth.

Railway, storage buckets, updating, health checks and the rest are in the
[self-hosting guide](docs/content/docs/self-hosting/index.mdx).

## The companion

Each moderator can install a small Windows program that reads VRChat's log while they play and
reports who comes and goes in your group's instances, plus a SteamVR overlay for the same thing in
VR. It pairs with your server through [my.modbot.co](https://my.modbot.co) using a one-time code,
and its token can only do what the client needs, never what a staff account can. See
[installing](docs/content/docs/companion/install.mdx) and
[pairing](docs/content/docs/companion/pairing.mdx).

## Where things live

| Project | What it is |
|---|---|
| [`src/Modbot.Server`](src/Modbot.Server/README.md) | The server: the API, the web app, the VRChat sync and the Discord bot, in one process |
| [`src/Modbot.Web`](src/Modbot.Web) | The web app your staff open in a browser, served by the server |
| [`src/Modbot.Companion.App`](src/Modbot.Companion.App/README.md) | The Windows companion and its SteamVR overlay |
| [`src/Modbot.Landing`](src/Modbot.Landing/README.md) | `modbot.co`, the landing page |
| [`src/Modbot.My`](src/Modbot.My/README.md) | `my.modbot.co`, where a moderator finds their server and pairs a client |
| [`src/Modbot.Cloud`](src/Modbot.Cloud/README.md) | `cloud.modbot.co`, which keeps the companions' backup |
| [`docs`](docs/README.md) | The documentation site: hosting, setup, usage and the API reference |

<details>
<summary>Everything else in the repository</summary>

| Path | Contents |
|---|---|
| [`.agent/specs/`](.agent/specs/) | Design documents, with the reasoning behind every decision. Read before changing behaviour. |
| [`.agent/plans/`](.agent/plans/) | Implementation plans, task by task |
| [`.agent/research/`](.agent/research/) | Empirical findings about VRChat's API and logs, with fixtures |
| [`tests/`](tests/) | One test project per area, plus shared test support |
| `explore/` | A scratch tool for probing the live VRChat API. Not part of the product. |

</details>

## Contributing

```bash
dotnet build Modbot.slnx
dotnet run --project tests/Modbot.Core.Tests -c Release    # one project per area under tests/
```

The tests are run directly, not with `dotnet test`, and the data tests need Docker, because they run against
real PostgreSQL. [`CLAUDE.md`](CLAUDE.md) explains why, along with the naming and writing conventions
this project holds to.

Contributions are covered by [`CLA.md`](CLA.md): you keep your copyright, and the project gets a
licence broad enough to keep its licensing coherent over time.

## Privacy

[`PRIVACY_POLICY.md`](PRIVACY_POLICY.md), also published at
[modbot.co/privacy](https://modbot.co/privacy). It answers two sets of questions: one for people in
a group whose moderators run Modbot, and one for operators running it: what a copy of Modbot
records, what it sends out, and how to stop each of those.

## Licence

[AGPL-3.0](LICENSE). You may use, modify, self-host and fork Modbot. If you run a **modified** Modbot
as a network service, you must offer its source to your users. That clause is the reason for
choosing AGPL over a permissive licence.

The name and logo are not granted by the licence, so please pick your own name if you fork. See
[`TRADEMARK.md`](TRADEMARK.md).

---

<sub>Modbot is not endorsed by or affiliated with VRChat Inc. or Discord Inc. VRChat is a trademark
of VRChat Inc. Discord is a trademark of Discord Inc. SteamVR is a trademark of Valve Corporation.
Windows is a trademark of Microsoft Corporation. Docker is a trademark of Docker, Inc. PostgreSQL is
a trademark of the PostgreSQL Community Association of Canada. Modbot and its logo are trademarks of
the Modbot project.</sub>
