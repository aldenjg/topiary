#!/usr/bin/env python3
"""
Generates every form of the Topiary app mark from one geometry definition.

The mark is a two-tier topiary: a shrub pruned into deliberate spheres, which is
what the app does to a sprawling filesystem. Flat fills, no gradients, so it stays
crisp from 256 px down to the 16 px the taskbar actually draws.

Outputs (all regenerated, all committed):
    topiary.ico        multi-resolution, for the WPF window, the exe and the installer
    topiary.svg        vector source, used as the web favicon
    topiary-256.png    for the README and anywhere a raster is easier

Run:  python assets/generate-icon.py
Needs: Pillow (pip install Pillow). No other dependency, no network.
"""

from pathlib import Path
from PIL import Image, ImageDraw

OUT = Path(__file__).resolve().parent

# --- palette ---------------------------------------------------------------
# Green is the UI's own --color-cat-video; clay gives the warm/cool contrast that
# keeps the mark legible on a light taskbar and a dark one alike.
GREEN      = (25, 158, 112, 255)
GREEN_DARK = (17, 118, 83, 255)
CLAY       = (181, 115, 79, 255)
CLAY_LIGHT = (203, 136, 98, 255)
TRUNK      = (122, 104, 88, 255)

# --- geometry, on a 256-unit grid ------------------------------------------
# Each tier is drawn as a dark disc with a slightly smaller light disc inset up
# and to the left. That leaves a thin darker rim the whole way round — definition
# against any background — thickening into a shadow at the lower right.
LOWER = dict(cx=128, cy=152, r=60)
UPPER = dict(cx=128, cy=46,  r=32)
INSET, LIFT = 5, 3          # highlight disc: radius reduction, offset up-left

TRUNK_BOX  = (120, 28, 136, 212)
POT_BODY   = ((83, 224), (173, 224), (161, 246), (95, 246))
POT_RIM    = (76, 204, 180, 224)
POT_RIM_R  = 8

GRID = 256
SUPERSAMPLE = 8             # render at 2048, then filter down
ICO_SIZES = (16, 20, 24, 32, 40, 48, 64, 96, 128, 256)


def _draw(draw, scale):
    def u(v):
        return v * scale

    def disc(cx, cy, r, fill):
        draw.ellipse([u(cx - r), u(cy - r), u(cx + r), u(cy + r)], fill=fill)

    def tier(cx, cy, r):
        disc(cx, cy, r, GREEN_DARK)
        disc(cx - LIFT, cy - LIFT, r - INSET, GREEN)

    x0, y0, x1, y1 = TRUNK_BOX
    draw.rectangle([u(x0), u(y0), u(x1), u(y1)], fill=TRUNK)
    tier(**LOWER)
    tier(**UPPER)
    draw.polygon([(u(x), u(y)) for x, y in POT_BODY], fill=CLAY)
    draw.rounded_rectangle([u(v) for v in POT_RIM], radius=u(POT_RIM_R), fill=CLAY_LIGHT)


def render_master():
    size = GRID * SUPERSAMPLE
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    _draw(ImageDraw.Draw(img), SUPERSAMPLE)
    return img


def svg():
    def rgb(c):
        return "#%02x%02x%02x" % c[:3]

    def tier(t):
        return (
            f'  <circle cx="{t["cx"]}" cy="{t["cy"]}" r="{t["r"]}" fill="{rgb(GREEN_DARK)}"/>\n'
            f'  <circle cx="{t["cx"] - LIFT}" cy="{t["cy"] - LIFT}" r="{t["r"] - INSET}" fill="{rgb(GREEN)}"/>\n'
        )

    x0, y0, x1, y1 = TRUNK_BOX
    px0, py0, px1, py1 = POT_RIM
    points = " ".join(f"{x},{y}" for x, y in POT_BODY)
    return (
        f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {GRID} {GRID}" '
        f'width="{GRID}" height="{GRID}" role="img" aria-label="Topiary">\n'
        f'  <title>Topiary</title>\n'
        f'  <rect x="{x0}" y="{y0}" width="{x1 - x0}" height="{y1 - y0}" fill="{rgb(TRUNK)}"/>\n'
        f'{tier(LOWER)}{tier(UPPER)}'
        f'  <polygon points="{points}" fill="{rgb(CLAY)}"/>\n'
        f'  <rect x="{px0}" y="{py0}" width="{px1 - px0}" height="{py1 - py0}" '
        f'rx="{POT_RIM_R}" fill="{rgb(CLAY_LIGHT)}"/>\n'
        f'</svg>\n'
    )


def main():
    master = render_master()

    # Pillow writes PNG-compressed frames above 255 px and BMP below, which is
    # what Explorer and the shell expect from a .ico.
    master.save(OUT / "topiary.ico", format="ICO", sizes=[(s, s) for s in ICO_SIZES])
    master.resize((256, 256), Image.LANCZOS).save(OUT / "topiary-256.png")
    (OUT / "topiary.svg").write_text(svg(), encoding="utf-8")

    print(f"wrote {OUT / 'topiary.ico'} ({', '.join(str(s) for s in ICO_SIZES)})")
    print(f"wrote {OUT / 'topiary-256.png'}")
    print(f"wrote {OUT / 'topiary.svg'}")


if __name__ == "__main__":
    main()
