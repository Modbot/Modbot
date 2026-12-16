"""Build launch-post.html: each post in launch-post.md drawn the way Discord shows it, with the plain text beside it.

    python explore/design/marketing/post_preview.py

Reads launch-post.md (the source of truth) and writes launch-post.html next to it. The images come
from out/; make them with `python explore/design/render.py`. Rerun this after editing the posts.
"""
import html
import os
import re

HERE = os.path.dirname(os.path.abspath(__file__))
SRC = os.path.join(HERE, "launch-post.md")
DST = os.path.join(HERE, "launch-post.html")


def discord(text: str) -> str:
    """The small part of Discord's markdown the posts use: bold, <links>, bare links, line breaks."""
    out = html.escape(text, quote=False)
    out = re.sub(r"\*\*(.+?)\*\*", r"<strong>\1</strong>", out)
    out = re.sub(r"&lt;(https?://[^&\s]+)&gt;", r'<a href="\1">\1</a>', out)
    out = re.sub(r'(?<!href=")(?<!">)(https?://[^\s<]+)', r'<a href="\1">\1</a>', out)
    lines = []
    for line in out.split("\n"):
        m = re.match(r"^(#{1,3}) (.+)$", line)
        lines.append(f'<div class="h{len(m.group(1))}">{m.group(2)}</div>' if m else line + "<br>")
    return "".join(lines)


def parse(md: str) -> list[dict]:
    posts = []
    for sec in re.split(r"^## ", md, flags=re.M)[1:]:
        title, _, body = sec.partition("\n")
        attach = re.search(r"^Attach: (.+)$", body, flags=re.M)
        images = re.findall(r"`([^`]+\.png)`", attach.group(1)) if attach else []
        block = re.search(r"^```\n(.*?)\n```", body, flags=re.M | re.S)
        if block:
            posts.append({"title": title.strip(), "images": images, "text": block.group(1)})
            continue
        for row in re.findall(r"^\| (\d+) \| `([^`]+)` \| (.+) \|$", body, flags=re.M):
            day, image, text = row
            posts.append({"title": f"{title.strip()}, day {day}", "images": [image], "text": text})
    return posts


def card(i: int, post: dict) -> str:
    imgs = "".join(f'<img src="out/{html.escape(n)}" alt="{html.escape(n)}">' for n in post["images"])
    grid = f'<div class="att n{min(len(post["images"]), 2)}">{imgs}</div>' if imgs else ""
    n = len(post["text"])
    over = " over" if n > 2000 else ""
    return f"""
<section>
  <h2>{html.escape(post["title"])}</h2>
  <div class="pair">
    <div class="discord">
      <div class="msg">
        <img class="av" src="../brand/icon-192.png" alt="">
        <div class="body">
          <div class="head"><span class="name">Modbot</span><span class="time">Today at 18:00</span></div>
          <div class="content">{discord(post["text"])}</div>
          {grid}
        </div>
      </div>
    </div>
    <div class="plain">
      <div class="bar"><span class="count{over}">{n:,} / 2,000</span><button data-i="{i}">Copy</button></div>
      <pre id="t{i}">{html.escape(post["text"])}</pre>
      <div class="files">{" · ".join(html.escape(x) for x in post["images"]) or "No image"}</div>
    </div>
  </div>
</section>"""


def main() -> None:
    with open(SRC, encoding="utf-8") as f:
        posts = parse(f.read())
    cards = "".join(card(i, p) for i, p in enumerate(posts))
    page = f"""<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<title>Modbot launch posts</title>
<style>
  body {{ margin: 0; background: #1e1f22; color: #dbdee1; font: 16px/1.375 "gg sans", "Noto Sans", "Segoe UI", system-ui, sans-serif; }}
  main {{ max-width: 1400px; margin: 0 auto; padding: 24px; }}
  h2 {{ font-size: 13px; text-transform: uppercase; letter-spacing: .04em; color: #949ba4; margin: 32px 0 8px; }}
  .pair {{ display: grid; grid-template-columns: minmax(0, 3fr) minmax(0, 2fr); gap: 16px; align-items: start; }}
  .discord {{ background: #313338; border-radius: 8px; padding: 16px 16px 16px 0; }}
  .msg {{ display: flex; gap: 16px; padding-left: 16px; }}
  .av {{ width: 40px; height: 40px; border-radius: 50%; flex: none; }}
  .body {{ min-width: 0; }}
  .head {{ display: flex; align-items: baseline; gap: 8px; }}
  .name {{ color: #f2f3f5; font-weight: 500; }}
  .time {{ color: #949ba4; font-size: 12px; }}
  .content {{ white-space: normal; overflow-wrap: anywhere; }}
  .content .h1 {{ font-size: 24px; line-height: 1.375; font-weight: 700; color: #f2f3f5; margin: 8px 0 0; }}
  .content .h2 {{ font-size: 20px; font-weight: 700; color: #f2f3f5; margin: 8px 0 0; }}
  .content .h3 {{ font-size: 16px; font-weight: 700; color: #f2f3f5; margin: 8px 0 0; }}
  .content strong {{ color: #f2f3f5; font-weight: 700; }}
  .content a {{ color: #00a8fc; text-decoration: none; }}
  .att {{ display: grid; gap: 4px; margin-top: 8px; max-width: 550px; }}
  .att.n2 {{ grid-template-columns: 1fr 1fr; }}
  .att img {{ width: 100%; border-radius: 8px; display: block; }}
  .plain {{ background: #2b2d31; border-radius: 8px; padding: 12px; }}
  .bar {{ display: flex; justify-content: space-between; align-items: center; margin-bottom: 8px; font-size: 13px; color: #949ba4; }}
  .count.over {{ color: #f23f43; }}
  button {{ background: #5865f2; color: #fff; border: 0; border-radius: 4px; padding: 4px 12px; font: inherit; cursor: pointer; }}
  pre {{ margin: 0; white-space: pre-wrap; overflow-wrap: anywhere; font: 13px/1.45 Consolas, monospace; color: #dbdee1; }}
  .files {{ margin-top: 8px; font-size: 12px; color: #949ba4; }}
  @media (max-width: 900px) {{ .pair {{ grid-template-columns: 1fr; }} }}
</style>
</head>
<body>
<main>{cards}
</main>
<script>
  document.querySelectorAll("button[data-i]").forEach(b => b.onclick = async () => {{
    await navigator.clipboard.writeText(document.getElementById("t" + b.dataset.i).textContent);
    b.textContent = "Copied";
    setTimeout(() => b.textContent = "Copy", 1200);
  }});
</script>
</body>
</html>
"""
    with open(DST, "w", encoding="utf-8", newline="\n") as f:
        f.write(page)
    print("wrote", os.path.relpath(DST, HERE), f"({len(posts)} posts)")


if __name__ == "__main__":
    main()
