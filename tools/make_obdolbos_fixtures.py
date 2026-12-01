#!/usr/bin/env python3
"""1.6.2 regression fixtures: the 'Obdolbos cocktail injector' hover on a dark stash grid.

Renders a dark 64px stash grid, a lighter highlighted 1x1 cell holding a syringe icon (bright cyan/grey diagonal
art, short name 'Obdolbos' painted along the top) and a black, 1px light-grey framed hover tooltip reading
'Obdolbos cocktail injector'. Variants:
  topright   tooltip above-right of the cell, over its top-right edge
  belowright tooltip below-right of the cursor (default Tarkov placement)
  card       as topright, plus this overlay's own 'several possible matches' card (white text, dark panel) drawn
             slightly overlapping the tooltip's bottom border, as seen in the bug report
  art        the highlighted cell has big bright syringe art and NO label (tooltip well away from the cell)
Output: tests/fixtures/obdolbos/<variant>.ppm.gz + manifest.tsv (file, cursorX, cursorY, tooltip x y w h, card x y w h)
Run: python3 tools/make_obdolbos_fixtures.py   (needs Pillow + DejaVu fonts)
"""
import gzip, os, random
from PIL import Image, ImageDraw, ImageFont

BOLD = "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"
REG = "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"
OUT = os.path.join(os.path.dirname(__file__), "..", "tests", "fixtures", "obdolbos")
W, H, P = 640, 480, 64


def scene(variant, seed=5):
    rng = random.Random(seed)
    img = Image.new("RGB", (W, H), (21, 21, 21))
    d = ImageDraw.Draw(img)
    ox, oy = P * 3 + 9, P * 2 + 13
    gx0, gy0 = ox % P, oy % P
    bold = ImageFont.truetype(BOLD, 11)
    for y0 in range(gy0 - P, H, P):
        for x0 in range(gx0 - P, W, P):
            if (x0, y0) != (ox, oy) and rng.random() < 0.45:
                b = rng.randint(30, 48)
                d.rectangle([x0 + 1, y0 + 1, x0 + P - 1, y0 + P - 1], fill=(b, b + 1, b))
                lab = rng.choice(["eTG-c", "Adrenalin", "Morphine", "Salewa", "AI-2"])
                d.text((x0 + P - 3, y0 + 2), lab, font=bold, fill=(225, 225, 225), anchor="ra")
                d.line([x0 + 14, y0 + 50, x0 + 50, y0 + 18], fill=(150, 175, 175), width=5)
    for x in range(gx0, W, P): d.line([x, 0, x, H], fill=(96, 96, 96))
    for y in range(gy0, H, P): d.line([0, y, W, y], fill=(96, 96, 96))

    d.rectangle([ox + 1, oy + 1, ox + P - 1, oy + P - 1], fill=(74, 76, 76))
    if variant == "art":
        # big bright syringe art across both bands, no lettering at all
        d.line([ox + 8, oy + 56, ox + 56, oy + 8], fill=(235, 238, 238), width=9)
        d.line([ox + 6, oy + 58, ox + 22, oy + 42], fill=(250, 250, 250), width=6)
        d.line([ox + 44, oy + 20, ox + 60, oy + 4], fill=(240, 240, 240), width=3)
    else:
        d.line([ox + 12, oy + 52, ox + 52, oy + 14], fill=(120, 200, 205), width=6)
        d.line([ox + 10, oy + 54, ox + 20, oy + 44], fill=(205, 210, 210), width=4)
        d.line([ox + 50, oy + 16, ox + 56, oy + 10], fill=(220, 225, 225), width=2)
        d.text((ox + 3, oy + 2), "Obdolbos", font=bold, fill=(232, 232, 232))
    cx, cy = ox + 40, oy + 22

    tip = "Obdolbos cocktail injector"
    tf = ImageFont.truetype(REG, 13)
    tw = int(d.textlength(tip, font=tf)) + 14
    th = 28
    if variant == "belowright":
        tx, ty = cx + 14, cy + 20
    elif variant == "art":
        tx, ty = ox + P + 90, oy - 120
    else:
        tx, ty = ox + P - 18, oy - th + 6
    d.rectangle([tx - 1, ty - 1, tx + tw, ty + th], fill=(96, 96, 96))
    d.rectangle([tx, ty, tx + tw - 1, ty + th - 1], fill=(10, 10, 10))
    d.text((tx + 7, ty + 6), tip, font=tf, fill=(228, 228, 228))
    card = None
    if variant == "card":
        cxx, cyy, cw, ch = tx - 20, ty + th - 2, 270, 150
        ov = Image.new("RGBA", (cw, ch), (14, 14, 14, 235))
        od = ImageDraw.Draw(ov)
        rf = ImageFont.truetype(REG, 12); bf = ImageFont.truetype(BOLD, 12)
        lines = [("SEVERAL POSSIBLE MATCHES", bf), ("3 candidates", rf), ("26x75mm flare cartridge (Green) · trader 2,795", rf),
                 ("Balaclava (Green) · trader 2,500", rf), ("TerraGroup Labs keycard (Green) · flea 922,827", rf),
                 ("Pick the right one in the main window", rf)]
        yy = 8
        for t, f in lines:
            od.text((10, yy), t, font=f, fill=(238, 238, 238)); yy += 22
        img.paste(ov.convert("RGB"), (cxx, cyy), ov)
        card = (cxx, cyy, cw, ch)
    return img, (cx, cy), (tx, ty, tw, th), card


def main():
    os.makedirs(OUT, exist_ok=True)
    rows = ["file\tcursorX\tcursorY\ttipX\ttipY\ttipW\ttipH\tcardX\tcardY\tcardW\tcardH"]
    for v in ["topright", "belowright", "card", "art"]:
        img, c, t, card = scene(v)
        name = f"{v}.ppm.gz"
        with gzip.GzipFile(os.path.join(OUT, name), "wb", mtime=0) as g:
            g.write(b"P6\n%d %d\n255\n" % img.size + img.tobytes())
        cd = card or (0, 0, 0, 0)
        rows.append("\t".join(map(str, [name, *c, *t, *cd])))
    open(os.path.join(OUT, "manifest.tsv"), "w").write("\n".join(rows) + "\n")


if __name__ == "__main__":
    main()
