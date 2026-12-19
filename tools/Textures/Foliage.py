"""Draws the pixel textures of the sample trees' foliage: a colour map with alpha and a normal map for each.

Run it from any folder with a Python that has numpy (Blender's Python has it):

    python tools/Textures/Foliage.py

It writes these files into samples/Trees and keeps the .meta files that are there:

- NeedlesColor.png and NeedlesNormal.png, 128 x 256 texels: a spray of a fir or a spruce. The cards of Fir.fbx and
  Spruce.fbx put u across the spray (0.6 m, the rib at u = 0.5) and v along it, one unit a metre. The texture
  repeats along v.
- AspenLeafColor.png and AspenLeafNormal.png, 64 x 64 texels: one aspen leaf over the uv square of a leaf of
  Aspen.fbx, the stalk at v = 0.

Each texel is covered or clear: the alpha is 0 or 1, for a masked material that the renderer reads with nearest
filtering. The mean colour of the green texels is the colour that the foliage materials had before they got a
texture, so the trees keep their tint. The colour of a clear texel is the colour of the covered texels near it, so
that the mips do not get dark at the edges. The same seed gives the same files.
"""
import math
import os
import struct
import zlib

import numpy as np

TREES = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', 'samples', 'Trees')
SEED = 7

# The linear colour of the materials before they got a texture: the mean of the green texels.
NEEDLES_MEAN = np.array([0.10, 0.20, 0.08])
LEAF_MEAN = np.array([0.20, 0.33, 0.07])

# The heights that the normal map reads, in texels, and how much the normals tilt to them.
NORMAL_STRENGTH = 1.5


def write_png(path, pixels):
    """Writes an 8-bit RGB or RGBA image, rows top first."""
    height, width, channels = pixels.shape
    rows = b''.join(b'\x00' + pixels[y].tobytes() for y in range(height))

    def chunk(tag, data):
        return struct.pack('>I', len(data)) + tag + data + struct.pack('>I', zlib.crc32(tag + data) & 0xFFFFFFFF)

    header = struct.pack('>IIBBBBB', width, height, 8, {3: 2, 4: 6}[channels], 0, 0, 0)
    with open(path, 'wb') as file:
        file.write(b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', header) + chunk(b'IDAT', zlib.compress(rows, 9))
                   + chunk(b'IEND', b''))


def to_srgb(linear):
    linear = np.clip(linear, 0, 1)
    return np.where(linear <= 0.0031308, linear * 12.92, 1.055 * linear ** (1 / 2.4) - 0.055)


def to_bytes(values):
    return np.clip(np.round(values * 255), 0, 255).astype(np.uint8)


class Canvas:
    """Covered texels, their linear colour, their height and their kind. A stroke covers each texel whose centre is
    in it. With wrap, a stroke that leaves the bottom or the top comes in at the other edge."""

    GREEN, WOOD = 1, 2

    def __init__(self, width, height, wrap):
        self.width, self.height, self.wrap = width, height, wrap
        self.covered = np.zeros((height, width), bool)
        self.colour = np.zeros((height, width, 3))
        self.lift = np.zeros((height, width))
        self.kind = np.zeros((height, width), np.uint8)

    def stroke(self, start, end, radius, colour, lift, kind):
        """A line from start to end, in texels (x right, y down), as wide as two radii."""
        (x0, y0), (x1, y1) = start, end
        reach = radius + 1
        xs = np.arange(max(0, int(min(x0, x1) - reach)), min(self.width, int(max(x0, x1) + reach) + 1))
        ys = np.arange(int(math.floor(min(y0, y1) - reach)), int(math.ceil(max(y0, y1) + reach)) + 1)
        if len(xs) == 0:
            return
        x, y = np.meshgrid(xs + 0.5, ys + 0.5)
        dx, dy = x1 - x0, y1 - y0
        along = np.clip(((x - x0) * dx + (y - y0) * dy) / max(dx * dx + dy * dy, 1e-9), 0, 1)
        inside = np.hypot(x - (x0 + along * dx), y - (y0 + along * dy)) <= radius
        rows = ys % self.height if self.wrap else ys
        keep = (rows >= 0) & (rows < self.height)
        rows, inside = rows[keep], inside[keep]
        cells = np.ix_(rows, xs)
        self.covered[cells] |= inside
        self.colour[cells] = np.where(inside[..., None], colour, self.colour[cells])
        self.lift[cells] = np.where(inside, np.maximum(self.lift[cells], lift), self.lift[cells])
        self.kind[cells] = np.where(inside, kind, self.kind[cells])

    def match_green(self, mean):
        """Scales the colour of the green texels so that their mean is the material's colour before."""
        green = self.covered & (self.kind == self.GREEN)
        self.colour[green] *= mean / self.colour[green].mean(0)

    def filled_colour(self):
        """The colour, with each clear texel given the mean of the covered texels near it: at each level of a
        pyramid of halves, a clear texel takes the colour of the level below it."""
        weight = self.covered.astype(float)
        levels = [(self.colour * weight[..., None], weight)]
        while min(levels[-1][1].shape) > 1:
            colour, weight = levels[-1]
            h, w = weight.shape[0] // 2, weight.shape[1] // 2
            levels.append((colour[:h * 2, :w * 2].reshape(h, 2, w, 2, 3).sum((1, 3)),
                           weight[:h * 2, :w * 2].reshape(h, 2, w, 2).sum((1, 3))))
        filled = levels[-1][0] / np.maximum(levels[-1][1], 1e-9)[..., None]
        for colour, weight in reversed(levels[:-1]):
            up = np.repeat(np.repeat(filled, 2, 0), 2, 1)
            up = np.pad(up, ((0, colour.shape[0] - up.shape[0]), (0, colour.shape[1] - up.shape[1]), (0, 0)), 'edge')
            share = np.clip(weight, 0, 1)[..., None]
            filled = colour / np.maximum(weight, 1e-9)[..., None] * share + up * (1 - share)
        return filled

    def normals(self, extra_lift=None):
        """Tangent-space normals of the height, +x along u and +y along v (up in the image), from a height that is
        blurred by one texel, so that a stroke one texel wide still rounds."""
        lift = self.lift + (0 if extra_lift is None else extra_lift)
        kernel = np.array([0.25, 0.5, 0.25])
        mode = 'wrap' if self.wrap else 'edge'
        lift = np.pad(lift, 1, mode=mode)
        lift = kernel[0] * lift[:-2] + kernel[1] * lift[1:-1] + kernel[2] * lift[2:]
        lift = kernel[0] * lift[:, :-2] + kernel[1] * lift[:, 1:-1] + kernel[2] * lift[:, 2:]
        lift = np.pad(lift, 1, mode=mode)
        slope_x = (lift[1:-1, 2:] - lift[1:-1, :-2]) * 0.5
        slope_y = (lift[:-2, 1:-1] - lift[2:, 1:-1]) * 0.5
        normal = np.dstack([-slope_x * NORMAL_STRENGTH, -slope_y * NORMAL_STRENGTH, np.ones_like(slope_x)])
        return normal / np.linalg.norm(normal, axis=2, keepdims=True)

    def save(self, name, normals):
        colour = np.dstack([to_bytes(to_srgb(self.filled_colour())), to_bytes(self.covered.astype(float))])
        write_png(os.path.join(TREES, f'{name}Color.png'), colour)
        write_png(os.path.join(TREES, f'{name}Normal.png'), to_bytes(normals * 0.5 + 0.5))
        print(f'{name}: {self.width} x {self.height}, {self.covered.mean():.0%} covered')


def draw_needles(random):
    """A spray: a rib up the middle, branchlets to each side that alternate, short shoots on the branchlets, and
    needles on all of them. Its texels are 4.7 mm across and 3.9 mm along."""
    width, height = 128, 256
    canvas = Canvas(width, height, wrap=True)
    across, along = 0.6 / width, 1.0 / height
    rib = width / 2
    wood = np.array([0.09, 0.06, 0.035])
    shades = [np.array([0.55, 0.55, 0.6]), np.array([0.8, 0.8, 0.8]), np.array([1.0, 1.0, 1.0]),
              np.array([1.3, 1.35, 1.15])]

    def point(x, y, angle, metres):
        """The texel that is `metres` from (x, y) at `angle` from +v, which is up in the image."""
        return x + math.sin(angle) * metres / across, y - math.cos(angle) * metres / along

    def twig(x, y, angle, metres, needle_metres, wood_radius):
        """A twig with its needles, each about one texel along it, to both sides and forward."""
        steps = max(1, int(metres / 0.004))
        for step in range(steps):
            t = (step + random.uniform(0, 1)) / steps
            base = point(x, y, angle, metres * t)
            for side in (-1, 1):
                turn = angle + side * math.radians(random.uniform(45, 75))
                length = needle_metres * random.uniform(0.8, 1.1) * (1 - 0.3 * t * t)
                shade = shades[min(3, int(random.uniform(0, 3)))]
                tip = point(*base, turn, length)
                canvas.stroke(base, tip, 0.5, NEEDLES_MEAN * shade, 0.6, Canvas.GREEN)
                canvas.stroke(point(*base, turn, length * 0.7), tip, 0.5, NEEDLES_MEAN * shades[3], 0.6,
                              Canvas.GREEN)
        canvas.stroke((x, y), point(x, y, angle, metres), wood_radius, wood * random.uniform(0.85, 1.2), 1.0,
                      Canvas.WOOD)

    # An even count of branchlets in one metre, so that the sides alternate across the seam of the repeat.
    count = 24
    for index in range(count):
        side = 1 if index % 2 else -1
        y = (index + random.uniform(-0.15, 0.15)) * height / count
        angle = side * math.radians(random.uniform(50, 60))
        reach = (0.3 - 0.02) / math.sin(abs(angle)) * random.uniform(0.85, 1.0)
        shoot, turn = 0.03 * random.uniform(0.5, 1.0), 1
        while shoot < reach * 0.85:
            room = 1 - shoot / reach
            x, y2 = point(rib, y, angle, shoot)
            twig(x, y2, angle + turn * math.radians(random.uniform(35, 50)),
                 0.07 * (0.4 + 0.6 * room) * random.uniform(0.8, 1.1), 0.016, 0.5)
            shoot += 0.03 * random.uniform(0.8, 1.2)
            turn = -turn
        twig(rib, y, angle, reach, 0.018, 0.5)
    # The rib over the branchlets, two texels wide, and its needles, drawn one time more across the seam.
    for offset in (0, height):
        twig(rib, offset, 0.0, 1.0, 0.02, 1.0)
    canvas.match_green(NEEDLES_MEAN)
    canvas.save('Needles', canvas.normals())


def draw_leaf(random):
    """An aspen leaf: round, widest below its middle, with a short point and a toothed edge, a midrib, side veins
    and a colour that moves between four greens. The leaf cups a little about its midrib."""
    size = 64
    canvas = Canvas(size, size, wrap=False)
    y, x = (np.mgrid[0:size, 0:size] + 0.5) / size
    u, v = x, 1 - y
    t = np.clip((v - 0.06) / 0.92, 0, 1)
    half = 0.47 * np.sin(np.pi * t ** 0.8) ** 0.9 * (1 - 0.25 * t)
    teeth = 0.015 * np.abs(np.sin(np.arctan2(v - 0.4, u - 0.5) * 24))
    canvas.covered = (np.abs(u - 0.5) <= half - teeth) & (t > 0) & (t < 1)

    # Smooth noise on a grid of 8 texels, cut into four greens.
    grid = random.normal(0, 1, (size // 8 + 2, size // 8 + 2))
    gy, gx = np.mgrid[0:size, 0:size] / 8.0
    i, j = gy.astype(int), gx.astype(int)
    fy, fx = gy - i, gx - j
    fy, fx = fy * fy * (3 - 2 * fy), fx * fx * (3 - 2 * fx)
    noise = ((grid[i, j] * (1 - fx) + grid[i, j + 1] * fx) * (1 - fy)
             + (grid[i + 1, j] * (1 - fx) + grid[i + 1, j + 1] * fx) * fy)
    light = 0.6 * noise - 1.5 * np.abs(u - 0.5)
    step = np.digitize(light, np.quantile(light[canvas.covered], [0.25, 0.5, 0.75]))
    greens = np.array([[0.8, 0.85, 0.9], [0.95, 0.95, 0.95], [1.05, 1.05, 1.0], [1.2, 1.15, 1.05]])
    canvas.colour = LEAF_MEAN * greens[step]
    canvas.kind[:] = Canvas.GREEN

    vein = LEAF_MEAN * np.array([1.35, 1.25, 1.3])
    covered = canvas.covered.copy()

    def texel(uu, vv):
        return uu * size, (1 - vv) * size

    canvas.stroke(texel(0.5, 0.02), texel(0.5, 0.92), 0.5, vein, 1.0, Canvas.GREEN)
    for index in range(5):
        start = 0.12 + index * 0.15
        for side in (-1, 1):
            end = start + 0.17
            reach = 0.47 * math.sin(math.pi * min(end, 0.95) ** 0.8) * 0.75
            canvas.stroke(texel(0.5, start), texel(0.5 + side * reach, end), 0.5, vein, 0.6, Canvas.GREEN)
    # The veins stay inside the outline of the leaf.
    canvas.covered &= covered
    cup = 2.0 * (1 - ((u - 0.5) / 0.5) ** 2)
    canvas.match_green(LEAF_MEAN)
    canvas.save('AspenLeaf', canvas.normals(cup))


if __name__ == '__main__':
    random = np.random.default_rng(SEED)
    draw_needles(random)
    draw_leaf(random)
