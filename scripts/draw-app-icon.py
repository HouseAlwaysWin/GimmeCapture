"""Draws the app's icon and writes it to src/GimmeCapture/Assets: app.ico, app_icon_256.png and app_icon_64.png, and for
the Microsoft Store to packaging/msix/Assets (the package's logos) and docs/store/assets (the listing's).

The corners of a capture selection around a lens with its shutter blades, in the theme's colours
(Styles/GimmeTheme.axaml). Original artwork, drawn by this file alone. Below 48 pixels the lens is larger and its blades are
fewer, of one red and wider apart, and in app_icon_64.png too, which the tray and the title bar show at 16-24 pixels: the
full drawing blurs into a red disc there.

    pip install pillow
    python scripts/draw-app-icon.py
"""
import math
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
ASSETS = ROOT / "src" / "GimmeCapture" / "Assets"
PACKAGE, LISTING = ROOT / "packaging" / "msix" / "Assets", ROOT / "docs" / "store" / "assets"

RED, DEEP, BLACK, SILVER = (230, 0, 18), (144, 0, 0), (18, 18, 18), (224, 224, 224)
C = 512  # the centre, on a 1024 canvas


def mix(a, b, t):
    return tuple(round(x + (y - x) * t) for x, y in zip(a, b))


def pol(r, deg):
    a = math.radians(deg)
    return C + r * math.cos(a), C + r * math.sin(a)


def draw(small=False, ss=4):
    N = 1024 * ss; s = lambda *v: [x * ss for x in v]
    P = lambda pts: [(x * ss, y * ss) for x, y in pts]
    glow = Image.radial_gradient('L').resize((N, N))            # 0 in the middle, 255 at the edge
    base = Image.composite(Image.new('RGB', (N, N), (12, 10, 11)), Image.new('RGB', (N, N), (72, 4, 12)), glow.point(lambda v: min(255, int(v * 1.35))))
    d = ImageDraw.Draw(base)
    disc = lambda r, f, o=None, w=0: d.ellipse(s(C - r, C - r, C + r, C + r), fill=f, outline=o, width=round(w * ss))
    # Selection corners, their outer corner clipped as the app's buttons are.
    inset, arm, th, cut = (56, 220, 84, 56) if small else (128, 236, 58, 58)
    for fx in (0, 1):
        for fy in (0, 1):
            m = [(inset + cut, inset), (inset + arm, inset), (inset + arm - th * .55, inset + th), (inset + cut + th * .42, inset + th),
                 (inset + th, inset + cut + th * .42), (inset + th, inset + arm - th * .55), (inset, inset + arm), (inset, inset + cut)]
            d.polygon(P([(1024 - x if fx else x, 1024 - y if fy else y) for x, y in m]), fill=RED)
    if small:
        disc(330, SILVER); disc(296, RED)
        opening, rim = 128, 300
        for i in range(6):
            d.line(P([pol(opening, i * 60), pol(rim, i * 60 + 59)]), fill=BLACK, width=40 * ss)
        d.polygon(P([pol(opening, i * 60) for i in range(6)]), fill=BLACK)
    else:
        disc(300, SILVER); disc(280, BLACK)
        # Eight shutter blades, light and dark in turn, each edge running from the opening to the rim.
        opening, rim = 118, 268
        for i in range(8):
            a = i * 45
            blade = [pol(opening, a), pol(opening, a + 45), pol(rim, a + 88), pol(rim, a + 66), pol(rim, a + 44)]
            d.polygon(P(blade), fill=mix(RED, DEEP, .2 + .6 * (i % 2)))
            d.line(P([pol(opening, a), pol(rim, a + 44)]), fill=BLACK, width=7 * ss)
        d.polygon(P([pol(opening - 2, i * 45) for i in range(8)]), fill=BLACK)
        disc(50, RED); disc(24, BLACK)
    mask = Image.new('L', (N, N), 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, N - 1, N - 1), radius=(190 if small else 215) * ss, fill=255)
    if not small:
        d.rounded_rectangle((5 * ss, 5 * ss, N - 5 * ss, N - 5 * ss), radius=210 * ss, outline=(110, 6, 14), width=10 * ss)
    out = base.convert('RGBA'); out.putalpha(mask)
    return out


def main():
    full, simple = draw(), draw(small=True)
    at = lambda size, image: image.resize((size, size), Image.LANCZOS)
    icons = [at(size, simple if size < 48 else full) for size in (16, 20, 24, 32, 40, 48, 64, 128, 256)]
    icons[-1].save(ASSETS / "app.ico", sizes=[i.size for i in icons], append_images=icons[:-1])
    at(256, full).save(ASSETS / "app_icon_256.png", optimize=True)
    at(64, simple).save(ASSETS / "app_icon_64.png", optimize=True)

    PACKAGE.mkdir(parents=True, exist_ok=True)
    LISTING.mkdir(parents=True, exist_ok=True)
    art = lambda size: at(size, simple if size < 48 else full)
    for scale in (100, 200, 400):
        art(50 * scale // 100).save(PACKAGE / f"StoreLogo.scale-{scale}.png", optimize=True)
        art(44 * scale // 100).save(PACKAGE / f"Square44x44Logo.scale-{scale}.png", optimize=True)
        # A Start tile, the icon at two thirds of it.
        tile = Image.new('RGBA', (150 * scale // 100,) * 2)
        tile.alpha_composite(art(100 * scale // 100), (25 * scale // 100,) * 2)
        tile.save(PACKAGE / f"Square150x150Logo.scale-{scale}.png", optimize=True)
    # The taskbar and Start list; "unplated" is the one Windows draws without a coloured square behind it.
    for size in (16, 20, 24, 32, 48, 64, 256):
        for form in ("", "_altform-unplated", "_altform-lightunplated"):
            art(size).save(PACKAGE / f"Square44x44Logo.targetsize-{size}{form}.png", optimize=True)
    at(300, full).save(LISTING / "app-tile-300.png", optimize=True)


if __name__ == "__main__":
    main()
