"""Video Downloader app icon: dark rounded tile with a coral/violet gradient glow,
white clapperboard frame with a download arrow inside. Drawn per size with 8x supersampling.

Usage (needs Pillow): python tools\make_icon.py <out-dir>
Then copy <out-dir>\app.ico to src\YTDownloader\Assets\app.ico. preview.png shows every size."""
import math, sys, os
from PIL import Image, ImageDraw, ImageFilter, ImageChops

SS = 8
CORAL = (240, 122, 88)
VIOLET = (124, 92, 255)
WHITE = (255, 255, 255, 255)


def lerp(a, b, t):
    return tuple(int(round(a[i] + (b[i] - a[i]) * t)) for i in range(len(a)))


def rounded_mask(n, box, r):
    m = Image.new("L", (n, n), 0)
    ImageDraw.Draw(m).rounded_rectangle(box, radius=r, fill=255)
    return m


def background(n):
    """Dark tile: vertical dark gradient + diagonal coral->violet glow + faint rim."""
    m = 256
    tile = Image.new("RGBA", (m, m))
    px = tile.load()
    for y in range(m):
        for x in range(m):
            u, v = x / m, y / m
            base = lerp((30, 29, 28), (12, 12, 12), v)
            # glows: coral top-left, violet bottom-right
            dc = math.hypot(u - 0.0, v - 0.0)
            dv = math.hypot(u - 1.0, v - 1.0)
            gc = max(0.0, 1 - dc / 1.0) ** 1.6 * 0.70
            gv = max(0.0, 1 - dv / 1.0) ** 1.6 * 0.72
            c = lerp(base, CORAL, gc)
            c = lerp(c, VIOLET, gv)
            px[x, y] = c + (255,)
    tile = tile.resize((n, n), Image.BICUBIC)
    margin = n * 0.04
    r = n * 0.21
    mask = rounded_mask(n, (margin, margin, n - margin, n - margin), r)
    out = Image.new("RGBA", (n, n), (0, 0, 0, 0))
    out.paste(tile, (0, 0), mask)
    # thin gradient rim (coral -> violet) for definition on dark taskbars
    rim_w = max(1, int(n * 0.008))
    rim = Image.new("RGBA", (m, m), (0, 0, 0, 0))
    rpx = rim.load()
    for y in range(m):
        for x in range(m):
            t = (x + y) / (2 * m)
            rpx[x, y] = lerp(CORAL, VIOLET, t) + (150,)
    rim = rim.resize((n, n), Image.BICUBIC)
    outer = rounded_mask(n, (margin, margin, n - margin, n - margin), r)
    inner = rounded_mask(n, (margin + rim_w, margin + rim_w, n - margin - rim_w, n - margin - rim_w), r - rim_w)
    ring = ImageChops.subtract(outer, inner)
    out.alpha_composite(Image.composite(rim, Image.new("RGBA", (n, n), (0, 0, 0, 0)), ring))
    return out


def round_line(d, p1, p2, w, fill=WHITE):
    d.line([p1, p2], fill=fill, width=int(w))
    for p in (p1, p2):
        d.ellipse((p[0] - w / 2, p[1] - w / 2, p[0] + w / 2, p[1] + w / 2), fill=fill)


def glyph(n, small):
    """White clapperboard + download arrow on a transparent layer of size n."""
    k = 1.16 if small else 1.0  # small sizes: glyph fills more of the tile
    s = lambda v: v * n * k
    p = lambda v: (0.5 + (v - 0.5) * k) * n
    stroke = s(0.072 if small else 0.052)
    x0, x1 = p(0.205), p(0.795)
    y0, y1 = p(0.235), p(0.775)
    rad = s(0.10)
    band = p(0.385)  # line under the clapper stripes

    layer = Image.new("RGBA", (n, n), (0, 0, 0, 0))
    d = ImageDraw.Draw(layer)

    # stripes in the top band, clipped to the board interior
    stripes = Image.new("RGBA", (n, n), (0, 0, 0, 0))
    sd = ImageDraw.Draw(stripes)
    count = 2 if small else 3
    span = x1 - x0
    sw = stroke * (1.25 if small else 1.15)
    for i in range(count):
        cx = x0 + span * (i + 1) / (count + 1)
        slant = s(0.055)
        sd.line([(cx - slant, band), (cx + slant, y0)], fill=WHITE, width=int(sw))
    interior = rounded_mask(n, (x0, y0, x1, y1), rad)
    clipped = Image.new("RGBA", (n, n), (0, 0, 0, 0))
    clipped.paste(stripes, (0, 0), interior)
    layer.alpha_composite(clipped)

    # frame outline + band line
    d.rounded_rectangle((x0, y0, x1, y1), radius=rad, outline=WHITE, width=int(stroke))
    d.line([(x0, band), (x1, band)], fill=WHITE, width=int(stroke))

    # download arrow in the body
    cx = p(0.5)
    body_top = band + stroke / 2
    body_bot = y1 - stroke / 2
    aw = stroke * (1.1 if small else 1.0)
    if small:
        top, tip = body_top + s(0.07), body_bot - s(0.075)
        head = s(0.13)
        round_line(d, (cx, top), (cx, tip), aw)
        round_line(d, (cx - head, tip - head), (cx, tip), aw)
        round_line(d, (cx + head, tip - head), (cx, tip), aw)
    else:
        top, tip = body_top + s(0.07), body_bot - s(0.07)
        head = s(0.105)
        round_line(d, (cx, top), (cx, tip), aw)
        round_line(d, (cx - head, tip - head), (cx, tip), aw)
        round_line(d, (cx + head, tip - head), (cx, tip), aw)
    return layer


def render(size):
    n = size * SS
    small = size <= 24
    img = background(n)
    g = glyph(n, small)
    # soft shadow under the glyph for depth (larger sizes only)
    if size >= 48:
        shadow = Image.new("RGBA", (n, n), (0, 0, 0, 0))
        shadow.paste((0, 0, 0, 140), (0, 0), g.split()[3])
        shadow = shadow.filter(ImageFilter.GaussianBlur(n * 0.012))
        img.alpha_composite(shadow, (0, int(n * 0.008)))
    img.alpha_composite(g)
    return img.resize((size, size), Image.LANCZOS)


if __name__ == "__main__":
    out = sys.argv[1]
    os.makedirs(out, exist_ok=True)
    sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
    imgs = {s: render(s) for s in sizes}
    for s, im in imgs.items():
        im.save(os.path.join(out, f"icon-{s}.png"))
    render(512).save(os.path.join(out, "icon-512.png"))
    imgs[256].save(os.path.join(out, "app.ico"), format="ICO", sizes=[(s, s) for s in sizes],
                   append_images=[imgs[s] for s in sizes if s != 256])
    # preview sheet on dark and light backgrounds
    sheet = Image.new("RGBA", (1450, 640), (32, 32, 32, 255))
    light = Image.new("RGBA", (1450, 320), (243, 243, 243, 255))
    sheet.paste(light, (0, 320))
    sheet.alpha_composite(render(512).resize((280, 280), Image.LANCZOS), (20, 20))
    x = 320
    for s in sizes:
        for yb in (140, 460):
            sheet.alpha_composite(imgs[s], (x, yb - s // 2))
        x += s + 18
    sheet.save(os.path.join(out, "preview.png"))
    print("ok")
