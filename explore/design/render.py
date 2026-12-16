"""Render the mock UI kit, the brand kit and the marketing pieces to PNG (and the brochure to PDF).

    python explore/design/render.py              # everything
    python explore/design/render.py poster       # only files whose name contains "poster"

Every element with a data-shot="<name>" attribute in the pages below is photographed on its own at
2x, so a 1080 x 1350 poster comes out 2160 x 2700 and stays sharp after Discord scales it. Files go
to explore/design/marketing/out/. A page whose <body> has data-pdf="<name>" is also printed to PDF.

Needs `pip install playwright` and `python -m playwright install chromium`. The pages load their
fonts from Google Fonts, so this needs the network.
"""
import os
import sys
from playwright.sync_api import sync_playwright

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "marketing", "out")
PAGES = [
    os.path.join(HERE, "ui-kit", "gallery.html"),
    os.path.join(HERE, "brand", "brand-kit.html"),
    *sorted(
        os.path.join(HERE, "marketing", f)
        for f in os.listdir(os.path.join(HERE, "marketing"))
        if f.endswith(".html")
    ),
]


def url(path: str) -> str:
    return "file:///" + path.replace(os.sep, "/")


def main() -> None:
    only = sys.argv[1] if len(sys.argv) > 1 else ""
    os.makedirs(OUT, exist_ok=True)
    with sync_playwright() as p:
        browser = p.chromium.launch()
        page = browser.new_page(viewport={"width": 1600, "height": 1000}, device_scale_factor=2)
        for path in PAGES:
            if only and only not in os.path.basename(path):
                continue
            if not os.path.exists(path):
                continue
            page.goto(url(path), wait_until="networkidle")
            page.evaluate("document.fonts.ready")
            page.wait_for_timeout(400)
            for el in page.query_selector_all("[data-shot]"):
                name = el.get_attribute("data-shot")
                target = os.path.join(OUT, f"{name}.png")
                el.screenshot(path=target)
                print("wrote", os.path.relpath(target, HERE))
            pdf = page.evaluate("document.body.dataset.pdf || ''")
            if pdf:
                target = os.path.join(OUT, f"{pdf}.pdf")
                page.emulate_media(media="print")
                page.pdf(path=target, prefer_css_page_size=True, print_background=True)
                page.emulate_media(media="screen")
                print("wrote", os.path.relpath(target, HERE))
        browser.close()


if __name__ == "__main__":
    main()
