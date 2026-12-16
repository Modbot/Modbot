import { buttonVariants } from '@/components/ui/button'
import { Feature, Page, Tiles } from '@/components/Site'
import { COMPANION_INSTALL_GUIDE, COMPANION_LINUX, COMPANION_WINDOWS } from '@/lib/links'
import { AppMock } from '@/mock/AppMock'
import { AnalyticsPanel } from '@/visuals/AnalyticsPanel'
import { CaseFileMock } from '@/visuals/CaseFileMock'
import { ChatMock } from '@/visuals/ChatMock'
import { DiscordCards } from '@/visuals/DiscordCards'
import { OverlayMock } from '@/visuals/OverlayMock'

/*
 * Every claim on this page is something Modbot does today (v1, 2026.12.0); the planned work lives on
 * /self-host under "Not built yet", which follows docs/content/docs/not-built-yet.mdx. When a feature changes, change its words here in the same commit. The words follow
 * the brand design (.agent/specs/2026-09-16-brand-design.md §6): plain, specific, no superlatives.
 */

/** @param privacy Whether the privacy policy was built, for the footer link. */
export function Features({ privacy = false }: { privacy?: boolean }) {
  return (
    <Page page="features" privacy={privacy}>
      <section aria-labelledby="features-title" className="mx-auto max-w-6xl px-4 pt-14 sm:px-6 md:pt-20">
        <div className="grid gap-5 lg:grid-cols-12 lg:items-end">
          {/* The home page already asks "What Modbot does."; this page is the answer, so it takes the
              name the header and the title use rather than repeating the question. */}
          <h1 id="features-title" className="display max-w-[18ch] text-[2.5rem] leading-[1] sm:text-[3.5rem] lg:col-span-6">
            Features.
          </h1>
          <p className="max-w-[34rem] text-lg text-pretty text-muted-foreground lg:col-span-6">
            Six tools for running a VRChat group, and the everyday parts underneath them.
          </p>
        </div>
      </section>

      {/* The visuals alternate sides so the page reads as a zigzag rather than six identical rows. */}
      <Feature
        id="live"
        sources={['VRChat', 'Client', 'Modbot']}
        title="Every instance, as it happens."
        lead="The Live page shows every instance the group has open, how full it is, and who arrived last."
        facts={[
          'Each group instance appears as it opens, with VRChat’s own head count.',
          'While a moderator’s companion is in the instance, you see each person.',
          'People with earlier mod actions stand out in the list.',
          'Redraws the moment someone joins or leaves, and holds its connection only while its tab is on screen.',
        ]}
        // Opened on a person, because the popups are the part of the page words cannot show.
        visual={
          <AppMock
            label="Sample of Modbot's Live page, with a person opened over it."
            startWith={[{ kind: 'world', id: 'wrld_harbor' }, { kind: 'person', id: 'usr_teaspoon' }]}
            play={false}
            className="h-[34rem]"
          />
        }
      />

      <Feature
        id="discord-bot"
        flip
        sources={['Discord']}
        title="Instance cards in your Discord."
        lead="The bot posts a card for each group instance and updates it as people come and go."
        facts={[
          'Role and ban sync, account linking, a join gate, tickets, role menus and a message log of edits and deletes.',
          <><code className="font-mono text-[0.9em]">/lookup</code> a person or <code className="font-mono text-[0.9em]">/recent</code> actions, and kick, ban or answer join requests from Discord.</>,
          'Names appear on a card only while a moderator’s companion is in the instance.',
          'Commands follow the same permissions as the web app.',
        ]}
        visual={<DiscordCards />}
      />

      <Feature
        id="case-files"
        sources={['Modbot']}
        title="Every ban gets a case file."
        lead="Pick the reasons, write it up, attach screenshots and clips."
        facts={[
          'PNG, JPEG, WebP, GIF, MP4 and WebM, checked by contents.',
          'Stored in S3-compatible storage, a mounted folder or PostgreSQL.',
          'Every edit is kept. A withdrawn case file stays on record.',
          'Bans copied from Discord wait on a Needs a reason tab until someone writes one.',
        ]}
        visual={<CaseFileMock />}
      />

      <Feature
        id="client"
        flip
        sources={['Client']}
        title="Who is in the instance, from a moderator’s own PC."
        lead="The companion reads VRChat’s log as you play and reports who comes and goes."
        facts={[
          'Windows 10 and 11, and Linux. No administrator rights needed.',
          'Pairs with your server through my.modbot.co using a one-time link. Its token cannot ban, kick or read the member list.',
          'In SteamVR, an overlay lists the instance, finds anyone by name, and buzzes the controller for a flagged join or a help call.',
          'On Windows, save a clip of the last minutes, or say “Modbot, clip that”.',
        ]}
        visual={<OverlayMock />}
        actions={
          <>
            <a href={COMPANION_WINDOWS} className={buttonVariants({ size: 'lg' })}>
              Download for Windows
            </a>
            <a href={COMPANION_LINUX} className={buttonVariants({ variant: 'outline', size: 'lg' })}>
              Download for Linux
            </a>
            <a href={COMPANION_INSTALL_GUIDE} className={buttonVariants({ variant: 'ghost', size: 'lg' })}>
              Install guide
            </a>
          </>
        }
      />

      <Feature
        id="ai"
        sources={['VRChat', 'Modbot']}
        title="AI help, with a provider you choose."
        lead="Connect a provider. Nothing goes to it until you do."
        facts={[
          <><strong className="font-semibold">Chat:</strong> ask about a person, a world or the group, using the asker&rsquo;s own permissions.</>,
          <><strong className="font-semibold">Flags:</strong> names and bios checked against term lists and AI topics. A moderator reviews every flag.</>,
          <><strong className="font-semibold">Insights:</strong> scheduled summaries of your group&rsquo;s figures.</>,
          'Money limits for everyone, a feature, a role or one person, and what each feature has cost.',
        ]}
        visual={<ChatMock />}
      />

      <Feature
        id="analytics"
        flip
        sources={['VRChat', 'Client', 'Modbot']}
        title="Four questions, one Stats page."
        lead="Each tab answers one, for your VRChat group and your Discord server side by side."
        facts={[
          <><strong className="font-semibold">Growth:</strong> is the community growing or shrinking, and what changed?</>,
          <><strong className="font-semibold">Activity:</strong> when is it busy, and where?</>,
          <><strong className="font-semibold">Moderation:</strong> who is doing the work, and when is nobody covering?</>,
          <><strong className="font-semibold">Regulars:</strong> do people come back, and who comes every week?</>,
        ]}
        visual={<AnalyticsPanel />}
      />

      <Everyday />
    </Page>
  )
}

/** The parts that carry no visual of their own, so they are one card section instead of six features. */
function Everyday() {
  const items: [string, string][] = [
    ['Now', 'The page Modbot opens on: what needs a decision, the open instances, and what happened since you last looked.'],
    ['Events', 'Plan an event once and publish it to VRChat, Discord, Google Calendar and the Twitch schedule.'],
    ['Flags and AutoMod', 'Rules for Discord messages and VRChat profiles, including names that look like a staff member’s.'],
    ['Audit log', 'One timeline from VRChat, Discord, the companions and Modbot itself.'],
    ['Members and bans', 'Search by name or id, filter by role, see who left and when.'],
    ['Reports and appeals', 'Members report a message from Discord; appeals against a ban are written down and answered.'],
    ['Points', 'A staff-only tally of who comes to your events, so regulars are easy to spot and thank.'],
    ['Roles', 'Administrator, Moderator and Viewer, or your own roles from Modbot’s permissions.'],
    ['Your own tools', 'API keys with scopes, WebSocket, long polling, signed webhooks and an MCP server.'],
  ]

  return (
    <section id="everyday" aria-labelledby="everyday-title" className="border-y bg-card">
      <div className="mx-auto max-w-6xl px-4 py-20 sm:px-6 md:py-28">
        <h2 id="everyday-title" className="display max-w-[16ch] text-[2.25rem] leading-[1.04] sm:text-[2.875rem]">
          The everyday parts.
        </h2>
        <Tiles items={items} className="mt-12" />
      </div>
    </section>
  )
}
