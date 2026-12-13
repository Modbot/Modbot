---
name: modbot-brand
description: Modbot's brand kit - the logo and mascot rules, colour tokens, type, shape and the two voices (on a screen, in marketing). Use before making or changing anything visual for Modbot - a page, an icon, a banner, an image, a colour, a headline - or when checking whether something is on brand.
---

# Modbot brand

The rules are written up in `.agent/specs/2026-09-16-brand-design.md`. Read it before changing a
token or the logo. The visual kit is `explore/design/brand/brand-kit.html` (render it with
`python explore/design/render.py brand-kit`; output `explore/design/marketing/out/brand-kit-*.png`
and `modbot-brand-kit.pdf`).

## The logo

- A small retro television drawn as a robot head: violet gradient casing, white screen face, two
  oval eyes, pink blush, two antennae, **one round ear on its right**. The single ear and the cloud
  under the full mascot are what keep it apart from other TV-head characters. Never drop them.
- Head only (`mascot-refined-icon-512.png`, `icon-*.png`): headers, app icons, avatars.
  Full mascot on its cloud (`mascot-refined-flat-512.png`): heroes, posters, the share image.
  One colour (`mark-indigo|black|white.svg`): print, favicons.
- Lockup: head at about 1.3x the cap height, then "Modbot" in Bricolage Grotesque 700, gap a third
  of the head.
- Never: inside a blurple circle or square (that is how Discord's moderation bots look), recoloured,
  stretched, rotated, redrawn, under 24 px, or beside a ban record, evidence, an audit log, an error
  or an empty state. One calm expression only.
- Assets live in `explore/design/brand/`; each web project's `public/` carries a copy (spec §7).

## Colour

Flat violet everywhere; the gradient lives only in the mascot artwork and, in marketing, as a
background wash. Tokens (light / dark):

| Token | Light | Dark |
|---|---|---|
| primary | `#5b4bd6` | `#6d5cf0` |
| link | `#5b4bd6` | `#a78bfa` |
| accent | `#edebff` | `#2a2547` |
| background | `#f7f6fb` | `#0f0e15` |
| card | `#ffffff` | `#17151f` |
| foreground | `#111113` | `#e6e6eb` |
| muted text | `#5c6475` | `#a5a3b8` |
| border | `#e4e2ee` | `#2a2738` |
| destructive / ok / warn / info | `#dc2626` `#15803d` `#b45309` `#0369a1` | `#f0526a` `#4ade80` `#fbbf24` `#38bdf8` |

The source of truth is `src/Modbot.Web/src/index.css`. Chart series are five fixed colours in a fixed
order; never reorder them. Check a new pair with `explore/design/brand/contrast.py`.

## Type and shape

- Display: **Bricolage Grotesque**, weight 640, width 96, tracking -0.02 em (tighter, -0.035 em, at
  poster sizes). Body: **IBM Plex Sans** with tabular numbers. Mono: **IBM Plex Mono** for ids, times,
  counts.
- Apps bundle fonts through `@fontsource`; nothing is fetched from a font service in a product.
- Radii: controls `rounded-md` (the moderator app narrows to `rounded-sm` and square panels), cards
  `rounded-xl`, pills `rounded-full`. One hairline border. Nothing glows in the interface.

## Two voices

| On a screen | In marketing |
|---|---|
| Controls, not explanations. Plain words a sixteen-year-old volunteer uses. No superlatives, no em dashes, no "coming soon". | One bold line may have an edge ("The last damned group management tool you'll ever need."). Everything under it is a fact someone can check in the product or the docs. |

Word list: profile not dossier, status not posture, poll rate not cadence, instance not room
(CLAUDE.md has the full list). The everyday line is "The open moderation & analytics engine for
VRChat & Discord." The launch line is "The last damned group management tool you'll ever need."
It goes in launch posts and community servers, not on modbot.co's own pages.

## Related skills

- Pictures of the product: `modbot-mock-ui`.
- Posters, brochures, Discord posts: `modbot-marketing`.
