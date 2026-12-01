#!/usr/bin/env python3
"""Builds the icon set for 190x4 Arsenal.

server/icons/*.png  - list icons served next to the catalog (96 px)
app/Assets/app.ico  - window and exe icon
app/Assets/mark.png - header mark

Sources are the sibling 190x4 projects on the VPS; PC Control and Arsenal get drawn icons
in the geometry of the 190x4 logo frame (dark plate, red stroke, cut corners).
"""
from pathlib import Path
from PIL import Image, ImageDraw

HERE = Path(__file__).resolve().parent.parent
SRC = Path("/root")
PLATE, RED, WHITE = (10, 10, 16, 255), (255, 45, 77, 255), (240, 240, 246, 255)
LIST_SIZE = 96

SOURCES = {
    "steam": "190x4-desktop/app/Assets/Icons/app-steam.png",
    "discord": "190x4-desktop/app/Assets/Icons/app-discord.png",
    "ninety": "190x4-Ninety/src-tauri/icons/icon.png",
    "desktop": "190x4-desktop/app/Assets/app.ico",
    "tg190x4": "190x4-desktop/app/Assets/Icons/app-tg190x4.png",
    "discord-kit": "190x4-discord-kit/src-tauri/icons/icon.png",
    "bloodmoon": "steam-theme-190x4/app/Assets/app.ico",
}


def load(path):
    im = Image.open(path)
    if hasattr(im, "ico"):
        im = im.ico.getimage(max(im.ico.sizes()))
    return im.convert("RGBA")


def frame(s):
    """The 190x4 logo plate: top-left and bottom-right corners cut, red stroke."""
    im = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    m, c, w = s * 0.03, s * 0.19, max(2, round(s * 0.024))
    pts = [(m + c, m), (s - m, m), (s - m, s - m - c), (s - m - c, s - m), (m, s - m), (m, m + c)]
    d.polygon(pts, fill=PLATE)
    d.line(pts + [pts[0]], fill=RED, width=w, joint="curve")
    return im, d


def pc_control(s=512):
    im, d = frame(s)
    u = s / 512
    # monitor
    d.rounded_rectangle([118 * u, 132 * u, 394 * u, 318 * u], radius=14 * u, outline=WHITE, width=round(16 * u))
    d.rectangle([236 * u, 318 * u, 276 * u, 360 * u], fill=WHITE)
    d.rounded_rectangle([186 * u, 356 * u, 326 * u, 378 * u], radius=8 * u, fill=WHITE)
    # remote signal in the screen
    for i, r in enumerate((44, 78)):
        box = [256 * u - r * u, 248 * u - r * u, 256 * u + r * u, 248 * u + r * u]
        d.arc(box, 225, 315, fill=RED, width=round((14 - i * 2) * u))
    d.ellipse([244 * u, 236 * u, 268 * u, 260 * u], fill=RED)
    return im


def arsenal(s=512):
    im, d = frame(s)
    u = s / 512
    # 2x2 rack of cut tiles: the set of apps, the first one armed
    tile, gap, x0, y0 = 118 * u, 30 * u, 123 * u, 123 * u
    for row in range(2):
        for col in range(2):
            x, y = x0 + col * (tile + gap), y0 + row * (tile + gap)
            c = 24 * u
            pts = [(x + c, y), (x + tile, y), (x + tile, y + tile - c), (x + tile - c, y + tile), (x, y + tile), (x, y + c)]
            if row == 0 and col == 0:
                d.polygon(pts, fill=RED)
            else:
                d.line(pts + [pts[0]], fill=WHITE, width=round(12 * u), joint="curve")
    return im


def main():
    out = HERE / "server" / "icons"
    out.mkdir(parents=True, exist_ok=True)
    for name, rel in SOURCES.items():
        load(SRC / rel).resize((LIST_SIZE, LIST_SIZE), Image.LANCZOS).save(out / f"{name}.png", optimize=True)
    pc_control().resize((LIST_SIZE, LIST_SIZE), Image.LANCZOS).save(out / "pc-control.png", optimize=True)
    big = arsenal(256)
    assets = HERE / "app" / "Assets"
    big.save(assets / "app.ico", sizes=[(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48), (64, 64), (128, 128), (256, 256)])
    big.resize((128, 128), Image.LANCZOS).save(assets / "mark.png", optimize=True)


if __name__ == "__main__":
    main()
