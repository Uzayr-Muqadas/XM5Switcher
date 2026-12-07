"""Generate XM5 Switcher icons: app.ico, pc.ico, phone.ico (neon headphones on dark tile)."""
import math, sys
from PIL import Image, ImageDraw, ImageFilter, ImageChops

OUT = sys.argv[1]
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]
SS = 4  # supersampling

THEMES = {
    "app":   ((0, 229, 255), (255, 46, 196)),   # cyan -> magenta
    "pc":    ((0, 229, 255), (64, 120, 255)),   # cyan -> blue
    "phone": ((255, 46, 196), (255, 150, 40)),  # magenta -> orange
}

def gradient(w, h, c1, c2):
    g = Image.new("RGBA", (w, h))
    px = g.load()
    for y in range(h):
        for x in range(w):
            t = (x + y) / (w + h - 2)
            px[x, y] = tuple(int(c1[i] + (c2[i] - c1[i]) * t) for i in range(3)) + (255,)
    return g

def headphone_mask(S, stroke):
    m = Image.new("L", (S, S), 0)
    d = ImageDraw.Draw(m)
    cx = S / 2
    # headband arc
    r = S * 0.30
    top = S * 0.20
    box = [cx - r, top, cx + r, top + 2 * r]
    d.arc(box, 180, 360, fill=255, width=stroke)
    # side drops from arc ends down to cups
    arc_y = top + r
    for sx in (cx - r, cx + r):
        d.line([(sx, arc_y), (sx, S * 0.58)], fill=255, width=stroke)
    # ear cups (rounded rects)
    cw, ch = S * 0.17, S * 0.27
    cy0 = S * 0.50
    for sx, sign in ((cx - r, -1), (cx + r, 1)):
        x0 = sx - cw / 2 + sign * S * 0.015
        d.rounded_rectangle([x0, cy0, x0 + cw, cy0 + ch], radius=cw * 0.45, fill=255)
    return m

def badge_mask(S, kind):
    m = Image.new("L", (S, S), 0)
    d = ImageDraw.Draw(m)
    if kind == "pc":   # little monitor, centre bottom between cups
        w, h = S * 0.20, S * 0.13
        x0, y0 = S / 2 - w / 2, S * 0.60
        d.rounded_rectangle([x0, y0, x0 + w, y0 + h], radius=S * 0.02, outline=255, width=max(1, int(S * 0.025)))
        d.rectangle([S / 2 - S * 0.012, y0 + h, S / 2 + S * 0.012, y0 + h + S * 0.04], fill=255)
        d.rectangle([S / 2 - S * 0.05, y0 + h + S * 0.04, S / 2 + S * 0.05, y0 + h + S * 0.055], fill=255)
    elif kind == "phone":
        w, h = S * 0.11, S * 0.20
        x0, y0 = S / 2 - w / 2, S * 0.58
        d.rounded_rectangle([x0, y0, x0 + w, y0 + h], radius=S * 0.025, outline=255, width=max(1, int(S * 0.025)))
        d.ellipse([S / 2 - S * 0.012, y0 + h - S * 0.045, S / 2 + S * 0.012, y0 + h - S * 0.021], fill=255)
    else:  # app: two arrows (switching)
        cy = S * 0.66
        lw = max(1, int(S * 0.025))
        d.line([(S * 0.42, cy - S * 0.03), (S * 0.58, cy - S * 0.03)], fill=255, width=lw)
        d.polygon([(S * 0.58, cy - S * 0.06), (S * 0.62, cy - S * 0.03), (S * 0.58, cy)], fill=255)
        d.line([(S * 0.42, cy + S * 0.04), (S * 0.58, cy + S * 0.04)], fill=255, width=lw)
        d.polygon([(S * 0.42, cy + S * 0.01), (S * 0.38, cy + S * 0.04), (S * 0.42, cy + S * 0.07)], fill=255)
    return m

def render(size, theme, name):
    S = size * SS
    c1, c2 = theme
    small = size <= 24
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))

    # dark rounded tile with gradient rim
    pad = int(S * (0.02 if small else 0.04))
    tile = Image.new("L", (S, S), 0)
    ImageDraw.Draw(tile).rounded_rectangle([pad, pad, S - pad - 1, S - pad - 1], radius=S * 0.22, fill=255)
    bg = Image.new("RGBA", (S, S), (12, 13, 26, 255))
    img.paste(bg, (0, 0), tile)
    rim = Image.new("L", (S, S), 0)
    rw = max(SS, int(S * 0.03))
    ImageDraw.Draw(rim).rounded_rectangle([pad, pad, S - pad - 1, S - pad - 1], radius=S * 0.22, outline=255, width=rw)
    grad = gradient(S, S, c1, c2)
    rim_alpha = rim.point(lambda v: int(v * (0.9 if small else 0.55)))
    img.alpha_composite(Image.merge("RGBA", (*grad.split()[:3], rim_alpha)))

    # headphones (thicker on tiny sizes)
    stroke = int(S * (0.11 if small else 0.075))
    hp = headphone_mask(S, stroke)
    if not small:
        glow = hp.filter(ImageFilter.GaussianBlur(S * 0.05)).point(lambda v: int(v * 0.85))
        img.alpha_composite(Image.merge("RGBA", (*grad.split()[:3], glow)))
    img.alpha_composite(Image.merge("RGBA", (*grad.split()[:3], hp)))

    # state badge only where it's legible
    if size >= 32:
        b = badge_mask(S, name)
        white = Image.new("RGBA", (S, S), (240, 245, 255, 255))
        img.alpha_composite(Image.merge("RGBA", (*white.split()[:3], b)))

    return img.resize((size, size), Image.LANCZOS)

for name, theme in THEMES.items():
    frames = [render(s, theme, name) for s in SIZES]
    frames[-1].save(f"{OUT}/{name}.ico", sizes=[(s, s) for s in SIZES], append_images=frames[:-1])
    frames[-1].save(f"{OUT}/{name}_preview.png")
    print("wrote", name)

# preview sheet: each icon at 256, 32, 16
sheet = Image.new("RGBA", (3 * 300, 330), (30, 30, 34, 255))
for i, name in enumerate(THEMES):
    big = Image.open(f"{OUT}/{name}_preview.png")
    sheet.alpha_composite(big, (i * 300 + 22, 10))
    for j, s in enumerate((32, 16)):
        sm = render(s, THEMES[name], name)
        sheet.alpha_composite(sm, (i * 300 + 110 + j * 50, 285))
sheet.save(f"{OUT}/icons_sheet.png")
