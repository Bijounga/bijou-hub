"""The two Liquid Glass wallpapers and the blurred copies the panels are cut from.

Run: python tools/themes/render_glass.py <folder with glass-tahoe-day.webp and glass-tahoe-dusk.webp>
Readability comes from the picture behind the pane, not from a thicker pane: the light copy has its dark parts
lifted, the dark copy has its bright parts turned down, until every kind of text the theme uses reaches 4.5:1
on a panel and on a tile (measured below, worst 1% of the picture).
"""
import os, sys
import numpy as np
from PIL import Image, ImageFilter, ImageEnhance

OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "Assets", "Themes")
W = [255] * 3
K = [18, 20, 26]
LOOKS = {
    # name: photo, saturation, darkest, brightest, sidebar / content / tile panes (color, opacity), inks
    "glasslight": ("tahoe-day", 1.45, 164, 274, ((W, .54), (W, .46), (W, .56)),
                   dict(ink="#1D1D1F", muted="#3D3D42", faint="#55555B", blue="#0059B8", red="#B3141B", brass="#8A4B00", green="#0F5E29")),
    "glassdark": ("tahoe-dusk", 1.7, 8, 74, ((K, .40), (K, .40), (W, .09)),
                  dict(ink="#F5F5F7", muted="#CBCBD2", faint="#B4B4BC", blue="#6CB8FF", red="#FF9A91", brass="#FFB340", green="#5FD97E")),
}


def light(c):
    c = c / 255
    return (np.where(c <= .03928, c / 12.92, ((c + .055) / 1.055) ** 2.4) * [.2126, .7152, .0722]).sum(-1)


def contrast(ink, bg):
    i, b = light(np.array([int(ink[k:k + 2], 16) for k in (1, 3, 5)], float)), light(bg)
    return float(np.percentile((np.maximum(i, b) + .05) / (np.minimum(i, b) + .05), 1))


def pane(bg, color, opacity):
    return bg * (1 - opacity) + np.array(color, float) * opacity


for name, (photo, sat, lo, hi, (side, page, tile), inks) in LOOKS.items():
    im = Image.open(os.path.join(sys.argv[1], f"glass-{photo}.webp")).convert("RGB")
    im.save(os.path.join(OUT, f"{name}.jpg"), quality=88, optimize=True)
    x = ImageEnhance.Color(im.resize((1280, 720), Image.LANCZOS).filter(ImageFilter.GaussianBlur(15))).enhance(sat)
    x = np.clip(lo + np.asarray(x).astype(float) * (hi - lo) / 255, 0, 255)
    Image.fromarray(x.astype("uint8")).save(os.path.join(OUT, f"{name}-blur.jpg"), quality=92, optimize=True)
    for where, bg in (("sidebar", pane(x[:, :150], *side)), ("page", pane(x[:, 150:], *page)), ("tile", pane(pane(x[:, 150:], *page), *tile))):
        print(f"{name} {where:8}", {k: round(contrast(v, bg), 1) for k, v in inks.items()})
