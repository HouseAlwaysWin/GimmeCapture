"""Makes the app's CJK fonts: Regular (400) instances of Google Fonts' variable Noto Serif TC and JP.

SkiaSharp and Avalonia draw only a variable font's default weight, and these two default to ExtraLight (200), so the
whole Chinese and Japanese UI was drawn in hairlines. A static Regular is what the UI asks for, and is smaller.

    pip install fonttools
    python scripts/make-cjk-fonts.py <folder with NotoSerif{TC,JP}-VariableFont_wght.ttf>

The variable fonts are on https://fonts.google.com/noto, and in this repository's history up to db0813c3.
"""
import pathlib
import sys

from fontTools.ttLib import TTFont
from fontTools.varLib import instancer

FONTS = pathlib.Path(__file__).resolve().parent.parent / "src" / "GimmeCapture" / "Assets" / "Fonts"
WEIGHT = 400


def make(source: pathlib.Path, target: pathlib.Path) -> None:
    font = TTFont(source)
    instancer.instantiateVariableFont(font, {"wght": WEIGHT}, inplace=True, updateFontNames=True)
    font["OS/2"].usWeightClass = WEIGHT
    font.save(target)
    print(f"{target.name}: {source.stat().st_size:,} -> {target.stat().st_size:,} bytes, "
          f"{font['name'].getDebugName(1)} / {font['name'].getDebugName(2)}")


if __name__ == "__main__":
    folder = pathlib.Path(sys.argv[1])
    out = pathlib.Path(sys.argv[2]) if len(sys.argv) > 2 else None
    for language in ("TC", "JP"):
        make(folder / f"NotoSerif{language}-VariableFont_wght.ttf",
             (out or FONTS / f"Noto_Serif_{language}") / f"NotoSerif{language}-Regular.ttf")
