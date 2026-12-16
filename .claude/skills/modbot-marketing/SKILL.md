---
name: modbot-marketing
description: Make Modbot marketing - launch images, posters, Discord post images, brochures, feature cards and the words that go with them - from the templates in explore/design/marketing. Use when asked for an ad, a poster, an announcement, a Discord or social post, a brochure or a flyer for Modbot.
---

# Modbot marketing

Read `modbot-brand` first (logo, colours, the two voices). Pictures of the product inside a piece
come from `modbot-mock-ui`, never from real screenshots.

## What exists

| File | Pieces (each `data-shot` becomes `out/<name>.png` at 2x) |
|---|---|
| `explore/design/marketing/launch.html` | `launch-wide` 1600x900 (Discord shows 16:9 uncropped), `launch-poster` 1080x1350 |
| `explore/design/marketing/posters.html` | `poster-1-case-files` … `poster-5-discord` 1080x1350, `dev-wide` 1600x900 for developer communities |
| `explore/design/marketing/brochure.html` | `brochure-1`, `brochure-2` and `modbot-brochure.pdf` (two pages, 1240x1754) |
| `explore/design/marketing/marketing.css` | Layout: `.art` with `.wide`, `.poster`, `.square`, `.banner`; `.headline`, `.lede`, `.kicker`, `.pill`, `.feature`, `.foot-bar`, `.shot` |
| `explore/design/marketing/launch-post.md` | Ready-to-paste Discord posts and a five-day feature series |
| `explore/design/banners.template.html` | The 1024x300 Discord channel banners (`python build.py banners && python banners.py`) |

Render: `python explore/design/render.py [part-of-file-name]`. Needs `pip install playwright` and
`python -m playwright install chromium`, and the network for fonts. Look at every PNG after
rendering; fix overflow and empty space before calling it done.

## Making a new piece

1. Copy the nearest `<section class="art ...">` into the page it belongs with, or a new
   `explore/design/marketing/<name>.html` that links `../ui-kit/kit.css` and `marketing.css`.
2. Give it a new `data-shot` name.
3. Structure: lockup top left, kicker (optional), one headline with one `<em>` phrase in violet,
   a lede of one or two sentences, one product picture, `foot-bar` with `modbot.co` and a section
   name. One idea per poster.
4. Sizes: Discord message image 1600x900; portrait poster 1080x1350; square 1080x1080; banner
   1500x500.

## Words

- The headline may have an edge. The lede and everything else are checkable facts. Before writing a
  claim, find its page in `docs/content/docs/` and make sure it is not on `not-built-yet.mdx`.
- Numbers in a picture belong to the made-up Lantern Social group, except facts about Modbot itself
  (operation count from `docs/openapi/modbot.json`, licence, stack), which must be current.
- API paths shown in a picture must exist in `docs/openapi/modbot.json`.
- No comparisons that name another bot. "VRChat's group tools" is fine; say what they lack only
  where the research backs it (`explore/design/brand/README.md`, Landing page section).
- Always "Not affiliated with VRChat Inc." on printed pieces.
- No em dashes. No "coming soon". Plain words.

## Posting

Posting to a Discord server or anywhere public is the owner's call. Prepare the images and the text;
never send them yourself unless asked in so many words.
