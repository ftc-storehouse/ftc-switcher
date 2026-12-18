"""Dawn cut-in: common offline paint tools. Python 3.13 / NumPy 2.5 / Pillow 12.3.

From any directory, run `python -B scripts/art/DawnSky.py` then
`python -B scripts/art/DawnEye.py`. The iris reflects the painted sunrise.
Use the test runner --render-v5-proof option for actual GPU frames.
No downloaded textures or fonts are required.
"""
from pathlib import Path
import math
import re
import numpy as np
from PIL import Image, ImageFilter, ImageDraw

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / 'src/FtcSwitcher/Assets/DawnArt'
OUT.mkdir(parents=True, exist_ok=True)
W, H = 1920, 1080


def rgb(c):
    if isinstance(c, str):
        return tuple(bytes.fromhex(c))
    return c


def sat(a):
    return np.clip(a, 0, 1)


def smooth(a, b, x):
    t = sat((x-a)/(b-a))
    return t*t*(3-2*t)


def ramp(t, *keys):
    cols = np.asarray([rgb(k[1]) for k in keys]).T
    pos = [k[0] for k in keys]
    return np.stack([np.interp(t, pos, c).astype('f') for c in cols], axis=-1)


def mix(a, b, t):
    return a + (np.asarray(rgb(b), 'f') - a)*t[..., None]


def bitmap(arr):
    return Image.fromarray(np.clip(arr + .5, 0, 255).astype('uint8'))


def save(name, pic):
    dest = OUT / f'Dawn{name}.png'
    pic.convert('RGBA').save(dest, compress_level=6)
    print(dest.name, pic.size, dest.stat().st_size, flush=True)


def bezier(p0, p1, p2, p3, count=90):
    t = np.linspace(0., 1., count)[:, None]
    return (1-t)**3*p0 + 3*(1-t)**2*t*p1 + 3*(1-t)*t*t*p2 + t**3*p3


def path(spec):
    # Compact absolute coordinates: initial pair, L, Q or C. Close implicitly.
    pts = iter(re.findall(r'[LCQ]|-?\d*\.?\d+', spec))

    def point():
        return np.array((float(next(pts)), float(next(pts))))

    p = point()
    line = [p]
    for op in pts:
        if op == 'L':
            line.append(point())
        elif op == 'Q':
            q, end = point(), point()
            line.extend(bezier(p, (p+2*q)/3, (end+2*q)/3, end, 54)[1:])
        elif op == 'C':
            line.extend(bezier(p, point(), point(), point())[1:])
        else:
            raise ValueError(spec)
        p = line[-1]
    return np.array(line)


def ribbon(curve, widths):
    # Variable-width brush with a normal at every point of the centreline.
    d = np.gradient(curve, axis=0)
    n = np.stack([-d[:, 1], d[:, 0]], axis=1)
    n /= np.maximum(.0001, np.linalg.norm(n, axis=1, keepdims=True))
    w = np.interp(np.linspace(0, 1, len(n)), np.linspace(0, 1, len(widths)), widths)
    side = n*w[:, None]*.5
    return np.concatenate([curve+side, (curve-side)[::-1]])


class Paint:
    """Supersample ink; composite only the bounding rectangle of each stroke."""
    def __init__(self, base=None, scale=2):
        self.s = scale
        self.img = Image.new('RGBA', (W*scale, H*scale))
        if base is not None:
            self.img = base.convert('RGBA').resize(self.img.size, Image.Resampling.BICUBIC)

    def finish(self):
        return self.img.resize((W, H), Image.Resampling.LANCZOS)

    def stamp(self, pts, col, alpha=1., soft=0., oval=False):
        s = self.s
        q = np.rint(np.asarray(pts)*s).astype('i')
        pad = int(soft*3.25*s)+2
        a, b = np.maximum(q.min(0)-pad, 0)
        c, d = np.minimum(q.max(0)+pad, self.img.size)
        if c <= a or d <= b:
            return
        box = tuple(map(int, (a, b, c, d)))
        mask = Image.new('L', (c-a, d-b))
        draw = ImageDraw.Draw(mask)
        corners = (q-(a, b)).ravel().tolist()
        (draw.ellipse if oval else draw.polygon)(corners, fill=round(alpha*255))
        if soft > 0:
            mask = mask.filter(ImageFilter.GaussianBlur(soft*s))
        if isinstance(col, Image.Image):
            piece = col.crop(box).convert('RGBA')
        else:
            piece = Image.new('RGBA', mask.size, rgb(col))
        piece.putalpha(mask)
        self.img.alpha_composite(piece, (int(a), int(b)))

    def fill(self, spec, *args):
        self.stamp(path(spec), *args)

    def line(self, spec, width, *args):
        p = path(spec) if isinstance(spec, str) else spec
        self.stamp(ribbon(p, width), *args)

    def dot(self, x, y, w, h, *args):
        self.stamp([(x-w, y-h), (x+w, y+h)], *args, oval=True)

    def gradient(self, *keys):
        row = ramp(np.arange(self.img.height)[:, None]/self.s, *keys)
        return bitmap(row).resize(self.img.size)
