"""Builds icon.ico: a bougainvillea floret (3 heart bracts + cream centre) drawn in the wallpaper's ASCII ramp.
Large sizes are real ASCII; 48 px and below use the solid shape, since glyphs turn to mush there.
Run: python make_icon.py  (needs Pillow; uses Windows' Consolas Bold)"""
import math
from PIL import Image, ImageDraw, ImageFont

RAMP = ' .:;+*ox%#@'
BG = (12, 10, 16)
HERE = __file__.rsplit('\\', 1)[0].rsplit('/', 1)[0] if ('\\' in __file__ or '/' in __file__) else '.'


def heart(cx, cy, size, ang):
    """Heart with its tip at (cx,cy), lobes pointing along ang."""
    pts = []
    for i in range(80):
        t = i / 80 * 2 * math.pi
        x = 16 * math.sin(t) ** 3
        f = (13 * math.cos(t) - 5 * math.cos(2 * t) - 2 * math.cos(3 * t) - math.cos(4 * t) + 17) * size / 30  # 0 at tip
        x *= size / 30
        pts.append((cx + f * math.cos(ang) - x * math.sin(ang), cy + f * math.sin(ang) + x * math.cos(ang)))
    return pts


def scene(n):
    """Vector floret on an n x n RGB canvas."""
    im = Image.new('RGB', (n, n), BG)
    d = ImageDraw.Draw(im)
    c = n / 2
    # leaves behind
    for ang in (math.radians(55), math.radians(200)):
        L = n * 0.46
        tip = (c + L * math.cos(ang), c + L * math.sin(ang))
        nx, ny = -math.sin(ang) * n * 0.13, math.cos(ang) * n * 0.13
        mid = (c + L * 0.5 * math.cos(ang), c + L * 0.5 * math.sin(ang))
        d.polygon([(c, c), (mid[0] + nx, mid[1] + ny), tip, (mid[0] - nx, mid[1] - ny)], fill=(46, 120, 52))
    # three bracts, darker rim then lighter body then a vein
    for k in range(3):
        ang = math.radians(-90 + 120 * k + 8)
        d.polygon(heart(c, c, n * 0.47, ang), fill=(150, 20, 95))
        d.polygon(heart(c + math.cos(ang) * n * 0.02, c + math.sin(ang) * n * 0.02, n * 0.39, ang), fill=(235, 60, 160))
        d.polygon(heart(c + math.cos(ang) * n * 0.05, c + math.sin(ang) * n * 0.05, n * 0.24, ang), fill=(255, 130, 205))
        d.line([(c, c), (c + math.cos(ang) * n * 0.30, c + math.sin(ang) * n * 0.30)], fill=(190, 35, 125), width=max(1, n // 60))
    r = n * 0.07
    d.ellipse([c - r, c - r, c + r, c + r], fill=(250, 240, 200))
    return im


def ascii_icon(n, cols):
    font_px = n / cols * 1.65
    font = ImageFont.truetype('consolab.ttf', round(font_px))
    cw = font.getlength('M')
    ch = font_px * 1.0
    rows = int(n / ch)
    cols = int(n / cw)
    src = scene(512).resize((cols, rows), Image.BOX)  # one pixel per character cell
    out = Image.new('RGBA', (n, n), (0, 0, 0, 0))
    d = ImageDraw.Draw(out)
    d.rounded_rectangle([0, 0, n - 1, n - 1], radius=n * 0.18, fill=BG + (255,))
    ox, oy = (n - cols * cw) / 2, (n - rows * ch) / 2
    for y in range(rows):
        for x in range(cols):
            r, g, b = src.getpixel((x, y))
            m = max(r, g, b)
            if m < 30:
                continue
            luma = 0.299 * r + 0.587 * g + 0.114 * b
            l = (0.55 * m + 0.45 * luma) / 255
            k = round(l ** 0.75 * (len(RAMP) - 1))
            if k == 0:
                continue
            boost = 255 / m  # glyph colour: the cell's hue at full brightness
            col = tuple(min(255, int(v * boost)) for v in (r, g, b))
            d.text((ox + x * cw, oy + y * ch), RAMP[k], font=font, fill=col)
    return out


def solid_icon(n):
    big = scene(n * 4).convert('RGBA')
    mask = Image.new('L', big.size, 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, big.width - 1, big.height - 1], radius=big.width * 0.18, fill=255)
    big.putalpha(mask)
    return big.resize((n, n), Image.LANCZOS)


if __name__ == '__main__':
    imgs = [ascii_icon(256, 26), ascii_icon(128, 20), ascii_icon(64, 14), solid_icon(48), solid_icon(32), solid_icon(16)]
    path = f'{HERE}/icon.ico'
    imgs[0].save(path, format='ICO', sizes=[(i.width, i.height) for i in imgs], append_images=imgs[1:])
    imgs[0].save(f'{HERE}/icon_preview.png')
    print('wrote', path)

