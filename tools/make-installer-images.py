"""Draws the installer's artwork from the app icon: the welcome/finish page (493x312, logo on the
left 164 px) and the banner on the other pages (493x58, logo at the right). WixUI wants .bmp files.
Run: python tools/make-installer-images.py   (needs Pillow)"""
from pathlib import Path
from PIL import Image, ImageChops, ImageDraw

root = Path(__file__).resolve().parent.parent
logo = Image.open(root / "AevumLux" / "Assets" / "AppIcon.png").convert("RGBA")
out = root / "AevumLux.Installer" / "Assets"
out.mkdir(exist_ok=True)

# The icon's own background colour, sampled well inside the rounded square.
w, h = logo.size
navy = logo.getpixel((w // 2, int(h * 0.2)))[:3]

# The icon sits on an opaque black margin: crop to the rounded square and cut its corners out.
rgb = logo.convert("RGB")
box = ImageChops.lighter(rgb, Image.new("RGB", rgb.size, (0, 0, 0))).point(lambda v: 255 if v > 14 else 0).convert("L").getbbox()
logo = logo.crop(box)

def fit(size):
    scaled = logo.resize((size, size), Image.LANCZOS)
    mask = Image.new("L", (size * 4, size * 4), 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, size * 4 - 1, size * 4 - 1), radius=int(size * 4 * 0.225), fill=255)
    scaled.putalpha(mask.resize((size, size), Image.LANCZOS))
    return scaled

# Welcome and finish pages: navy panel on the left with the logo, white on the right.
dialog = Image.new("RGB", (493, 312), "white")
dialog.paste(Image.new("RGB", (164, 312), navy), (0, 0))
mark = fit(120)
dialog.paste(mark, ((164 - 120) // 2, 70), mark)
dialog.save(out / "dialog.bmp")

# Banner: white, with the logo at the right, where the other pages expect a picture.
banner = Image.new("RGB", (493, 58), "white")
mark = fit(44)
banner.paste(mark, (493 - 44 - 10, 7), mark)
banner.save(out / "banner.bmp")
print("navy", navy)
