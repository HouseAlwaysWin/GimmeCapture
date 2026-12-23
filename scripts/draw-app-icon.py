"""Draws the app's icon and writes it to src/GimmeCapture/Assets: app.ico, app_icon_256.png and app_icon_64.png.

The corners of a capture selection around a lens in the form of a gothic rose window, in the theme's colours
(Styles/GimmeTheme.axaml). Original artwork, drawn by this file alone. Below 48 pixels the rose is left out, and in
app_icon_64.png too, which the tray and the title bar show at 16-24 pixels.

    pip install pillow
    python scripts/draw-app-icon.py
"""
import math
from pathlib import Path

from PIL import Image, ImageDraw

ASSETS = Path(__file__).resolve().parent.parent / "src" / "GimmeCapture" / "Assets"

RED, DEEP, BLACK, SILVER = (230, 0, 18), (144, 0, 0), (18, 18, 18), (224, 224, 224)
C = 512  # the centre, on a 1024 canvas


def mix(a, b, t):
    return tuple(round(x + (y - x) * t) for x, y in zip(a, b))


def pol(r, deg):
    a = math.radians(deg)
    return C + r * math.cos(a), C + r * math.sin(a)


def lancet(r0, r1, half, deg, n=60):
    # A pointed arch along a radius: narrow at the lens, widest halfway out, a point at the rim.
    side = []
    for i in range(n + 1):
        t = i / n
        w = half * math.sin(t / .5 * math.pi / 2) ** .9 if t <= .5 else half * (1 - ((t - .5) / .5) ** 1.7)
        side.append((r0 + (r1 - r0) * t, w))
    a = math.radians(deg); ux, uy = math.cos(a), math.sin(a)
    pts = [(C + r * ux - w * uy, C + r * uy + w * ux) for r, w in side] + [(C + r * ux + w * uy, C + r * uy - w * ux) for r, w in reversed(side)]
    return pts


def draw(small=False, ss=4):
    N = 1024 * ss; s = lambda *v: [x * ss for x in v]
    P = lambda pts: [(x * ss, y * ss) for x, y in pts]
    glow = Image.radial_gradient('L').resize((N, N))            # 0 in the middle, 255 at the edge
    base = Image.composite(Image.new('RGB', (N, N), (12, 10, 11)), Image.new('RGB', (N, N), (72, 4, 12)), glow.point(lambda v: min(255, int(v * 1.35))))
    d = ImageDraw.Draw(base)
    disc = lambda r, f, o=None, w=0: d.ellipse(s(C - r, C - r, C + r, C + r), fill=f, outline=o, width=round(w * ss))
    # Selection corners, their outer corner clipped as the app's buttons are.
    inset, arm, th, cut = (92, 268, 92, 62) if small else (128, 236, 58, 58)
    for fx in (0, 1):
        for fy in (0, 1):
            m = [(inset + cut, inset), (inset + arm, inset), (inset + arm - th * .55, inset + th), (inset + cut + th * .42, inset + th),
                 (inset + th, inset + cut + th * .42), (inset + th, inset + arm - th * .55), (inset, inset + arm), (inset, inset + cut)]
            d.polygon(P([(1024 - x if fx else x, 1024 - y if fy else y) for x, y in m]), fill=RED)
    if small:
        disc(236, SILVER); disc(190, BLACK); disc(150, RED); disc(58, BLACK)
    else:
        disc(300, SILVER); disc(280, BLACK)
        for i in range(8):
            d.polygon(P(lancet(102, 274, 57, i * 45 - 90)), fill=RED)
            d.polygon(P(lancet(128, 246, 35, i * 45 - 90)), fill=mix(RED, DEEP, .55))
            x, y = pol(232, i * 45 - 67.5); r = 23
            d.ellipse(s(x - r, y - r, x + r, y + r), fill=RED)
        disc(98, SILVER); disc(82, BLACK); disc(58, RED); disc(30, BLACK)
        d.ellipse(s(C - 44, C - 46, C - 18, C - 20), fill=(255, 255, 255))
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


if __name__ == "__main__":
    main()
