"""Draws the Dailyring app icon ("reward ring"): Assets/AppIcon.ico (+ a preview PNG).

A day's cycle ring that's nearly complete, a sparkle where it ends, and a check in the middle.

Run:  python make_icon.py <output folder>
Each size is drawn separately (8x supersampled) so small sizes stay crisp:
16-20 px use thicker strokes and drop the sparkle.
"""
import math
import sys
from pathlib import Path
from PIL import Image, ImageDraw

NAVY = "#1E2A4A"
TRACK = "#33406A"
GOLD = "#F5B83D"
CREAM = "#FFF3D6"
SIZES = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]


def draw_icon(size: int) -> Image.Image:
    ss = 8
    S = size * ss
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    p = lambda v: round(v * S)
    tiny = size <= 20

    # Tile
    inset = 0.02 if tiny else 0.04
    d.rounded_rectangle([p(inset), p(inset), p(1 - inset), p(1 - inset)], radius=p(0.22), fill=NAVY)

    # Ring: dim track, then the gold arc from 12 o'clock round to 210 degrees
    outer = 0.34 if tiny else 0.32
    width = 0.13 if tiny else 0.10
    box = [p(0.5 - outer), p(0.5 - outer), p(0.5 + outer), p(0.5 + outer)]
    d.arc(box, 0, 360, fill=TRACK, width=p(width))
    d.arc(box, -90, 210, fill=GOLD, width=p(width))

    mid = outer - width / 2
    point = lambda deg: (0.5 + mid * math.cos(math.radians(deg)), 0.5 + mid * math.sin(math.radians(deg)))
    sx, sy = point(-90)
    d.ellipse([p(sx - width / 2), p(sy - width / 2), p(sx + width / 2), p(sy + width / 2)], fill=GOLD)

    ex, ey = point(210)
    if tiny:
        d.ellipse([p(ex - width / 2), p(ey - width / 2), p(ex + width / 2), p(ey + width / 2)], fill=GOLD)
    else:
        # Sparkle where the ring ends, cut out from the ring with a navy outline
        r = 0.13 if size <= 32 else 0.11
        k, pad = r * 0.3, 0.03

        def star(rr, kk):
            return [(ex, ey - rr), (ex + kk, ey - kk), (ex + rr, ey), (ex + kk, ey + kk),
                    (ex, ey + rr), (ex - kk, ey + kk), (ex - rr, ey), (ex - kk, ey - kk)]

        d.polygon([(p(x), p(y)) for x, y in star(r + pad, k + pad * 0.6)], fill=NAVY)
        d.polygon([(p(x), p(y)) for x, y in star(r, k)], fill=CREAM)

    # Check mark
    w = p(0.10 if tiny else 0.07)
    pts = [(0.36, 0.51), (0.47, 0.62), (0.66, 0.41)] if tiny else [(0.38, 0.51), (0.47, 0.60), (0.64, 0.42)]
    pts = [(p(x), p(y)) for x, y in pts]
    d.line(pts, fill=CREAM, width=w, joint="curve")
    for x, y in (pts[0], pts[-1]):
        d.ellipse([x - w // 2, y - w // 2, x + w // 2, y + w // 2], fill=CREAM)

    return img.resize((size, size), Image.LANCZOS)


def main(out: Path) -> None:
    out.mkdir(parents=True, exist_ok=True)
    frames = [draw_icon(s) for s in SIZES]
    big = frames[-1]
    big.save(out / "AppIcon.ico", format="ICO", sizes=[(s, s) for s in SIZES], append_images=frames[:-1])
    big.save(out / "AppIcon.png")

    # Preview: large icon plus small sizes on light and dark backgrounds
    prev = Image.new("RGBA", (760, 300), "#FFFFFF")
    prev.paste(big, (22, 22), big)
    pd = ImageDraw.Draw(prev)
    pd.rectangle([300, 0, 760, 150], fill="#F3F3F3")
    pd.rectangle([300, 150, 760, 300], fill="#202020")
    for y in (51, 201):
        x = 330
        for s in (64, 48, 32, 24, 16):
            f = frames[SIZES.index(s)]
            prev.paste(f, (x, y + (48 - s) // 2), f)
            x += s + 36
    prev.save(out / "AppIcon-preview.png")


if __name__ == "__main__":
    main(Path(sys.argv[1] if len(sys.argv) > 1 else "."))
