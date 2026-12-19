"""Draws the app's icon (Assets/app.ico): a two-screen handheld with code blocks on its screens.
Run from the project folder: python Tools/make_icon.py"""
import io, struct, sys
from PIL import Image, ImageDraw

YELLOW, BLUE, ORANGE, GREEN = "#FFC21F", "#4C97FF", "#FF8C1A", "#40BF63"
SHELL, SHELL2, EDGE, SCREEN, KEYS = "#5560C8", "#6C78E6", "#2B3070", "#F4F7FF", "#E4E8FF"

def draw(size):
    """Everything is in 64ths of the icon; small sizes get fewer, bigger shapes."""
    k = max(8, 1024 // size) * size / 64
    im = Image.new("RGBA", (round(64 * k),) * 2)
    d = ImageDraw.Draw(im)
    def box(x0, y0, x1, y1, c, r=0): d.rounded_rectangle([round(x0*k), round(y0*k), round(x1*k) - 1, round(y1*k) - 1], round(r*k), fill=c)
    def block(x, y, w, h, c, hat=False, hole=None):
        """A code block: a dent in the top, a bump at the bottom, or a round hat."""
        if hat: d.ellipse([round(x*k), round((y-2.6)*k), round((x+14)*k), round((y+3.6)*k)], fill=c)
        box(x, y, x + w, y + h, c, 1.4)
        if not hat and size >= 48: box(x + 4, y - .4, x + 9, y + 1.6, SCREEN if hole is None else hole, .8)
        if size >= 48: box(x + 4, y + h - 1, x + 9, y + h + 1.8, c, .8)
    if size >= 48:
        box(5, 2, 59, 33, EDGE, 6);   box(6.2, 3.2, 57.8, 31.8, SHELL2, 5)
        box(5, 33, 59, 62, EDGE, 6);  box(6.2, 34.2, 57.8, 60.8, SHELL, 5)
        box(13, 30, 51, 36, EDGE, 2)                              # hinge
        box(12, 6.5, 52, 28.5, EDGE, 2.4); box(13, 7.5, 51, 27.5, SCREEN, 1.6)
        box(18, 38, 46, 58, EDGE, 2.4);    box(19, 39, 45, 57, SCREEN, 1.6)
        block(16.5, 19.3, 22, 6, BLUE, hole=YELLOW)
        block(16.5, 12.6, 30, 6, YELLOW, hat=True)
        block(21.5, 48.3, 15, 5.6, GREEN, hole=ORANGE)
        block(21.5, 42, 21, 5.6, ORANGE)
        box(9, 46.6, 16, 49.4, KEYS, .6); box(11.1, 44.5, 13.9, 51.5, KEYS, .6)   # D-pad
        for x, y in ((51.5, 44.6), (51.5, 51.4), (48.1, 48), (54.9, 48)): d.ellipse([round((x-1.5)*k), round((y-1.5)*k), round((x+1.5)*k), round((y+1.5)*k)], fill=KEYS)
    else:
        u = 64 / size   # one pixel
        def px(x0, y0, x1, y1, c, r=0): box(x0*u, y0*u, x1*u, y1*u, c, r*u)
        s = size / 16
        def p(*a): return [round(v * s) for v in a]
        px(*p(1, 0, 15, 8), EDGE if size >= 24 else SHELL2, 1.6*s);  px(*p(1, 8, 15, 16), EDGE if size >= 24 else SHELL, 1.6*s)
        if size >= 24: px(p(1)[0]+1, 1, p(15)[0]-1, p(8)[0]-1, SHELL2, 1.2*s); px(p(1)[0]+1, p(8)[0]+1, p(15)[0]-1, size-1, SHELL, 1.2*s)
        px(*p(3, 1, 13, 7), SCREEN, .4*s); px(*p(4, 9, 12, 15), SCREEN, .4*s)
        px(*p(4, 2, 12, 4), YELLOW, .3*s); px(*p(4, 4, 10, 6), BLUE, .3*s)
        px(*p(5, 10, 11, 12), ORANGE, .3*s); px(*p(5, 12, 9, 14), GREEN, .3*s)
    return im.resize((size, size), Image.LANCZOS)

sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
pics = []
for s in sizes:
    b = io.BytesIO(); draw(s).save(b, "PNG"); pics.append(b.getvalue())
out, at = struct.pack("<HHH", 0, 1, len(sizes)), 6 + 16 * len(sizes)
for s, p in zip(sizes, pics):
    out += struct.pack("<BBBBHHII", s % 256, s % 256, 0, 0, 1, 32, len(p), at); at += len(p)
open("Assets/app.ico", "wb").write(out + b"".join(pics))
if len(sys.argv) > 1:   # a sheet with every size, on light and dark
    sheet = Image.new("RGB", (900, 600), "#FFFFFF"); ImageDraw.Draw(sheet).rectangle([0, 300, 900, 600], fill="#202124")
    for row in (0, 300):
        x = 10
        for s in reversed(sizes): i = draw(s); sheet.paste(i, (x, row + 20), i); x += s + 12
        for j, s in enumerate((16, 24, 32)): i = draw(s).resize((s*3, s*3), Image.NEAREST); sheet.paste(i, (290 + j*110, row + 170), i)
    sheet.save(sys.argv[1])
