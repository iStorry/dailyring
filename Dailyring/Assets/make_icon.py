"""Draws the Dailyring app icon ("Sunrise D"): Assets/AppIcon.ico, AppIcon.png and a preview PNG.

The letter D as a sun rising: a solid orange D on a cream tile, its lower half cut by
horizon lines that get wider towards the bottom.

Run:  python make_icon.py <output folder>
Each size is drawn on its own pixel grid (8x supersampled) so small sizes stay crisp:
the number of horizon lines drops with size, and 16-20 px show a plain D.
"""
import sys
from pathlib import Path
from PIL import Image, ImageDraw

CREAM = "#FFEDD8"
ORANGE = "#FF5A1F"
SIZES = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
SS = 8


def lines_for(size: int) -> int:
    if size <= 20:
        return 0
    if size <= 24:
        return 1
    if size <= 40:
        return 2
    return 3


def draw_icon(size: int) -> Image.Image:
    S = size * SS
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    snap = lambda v: round(v * size) * SS          # to a whole target pixel
    tiny = size <= 20

    # Tile
    inset = 0.0 if tiny else 0.035
    d.rounded_rectangle([round(inset * S), round(inset * S), S - 1 - round(inset * S), S - 1 - round(inset * S)],
                        radius=round(0.225 * S), fill=CREAM)

    # The D: a stem as wide as half its height, then a half-disc
    h = 0.66 if tiny else 0.54
    left = 0.5 - h / 2 + 0.012                     # nudged right: the bowl reads lighter than the stem
    top, bottom = snap(0.5 - h / 2), snap(0.5 + h / 2)
    hp = bottom - top
    x0 = snap(left)
    d.rectangle([x0, top, x0 + hp // 2, bottom - 1], fill=ORANGE)
    d.pieslice([x0, top, x0 + hp, bottom - 1], -90, 90, fill=ORANGE)

    # Horizon lines across the lower half, starting just right of the stem's edge
    n = lines_for(size)
    if n:
        cut_from = x0 + round(hp * 0.2)
        horizon = 0.5                              # the sun is half risen: first cut at mid-height
        gaps = {1: [0.11], 2: [0.07, 0.10], 3: [0.05, 0.06, 0.075]}[n]   # cuts widen going down
        bands = {1: [], 2: [0.14], 3: [0.115, 0.085]}[n]      # and the bands between them thin out
        y = top + horizon * hp
        for i, g in enumerate(gaps):
            gy0 = round(y / SS) * SS
            gy1 = max(gy0 + SS, round((y + g * hp) / SS) * SS)
            d.rectangle([cut_from, gy0, x0 + hp, gy1 - 1], fill=CREAM)
            y = gy1 + (bands[i] * hp if i < len(bands) else 0)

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
