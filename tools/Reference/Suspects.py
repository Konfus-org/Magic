# The suspects of a comparison: the patches where Magic's light and the reference's differ most, in raw light and in
# both directions, each written as a crop at full size that a person or an agent reads in place of the whole picture.
# A leak is often a thin strip in a dark part of the picture, which the exposure of the whole picture crushes to black
# and which moves no number of the whole picture. So each crop takes the exposure of its own patch, and the dark
# pixels count here, where the patch ratios leave them out. tools/Reference/Compare.py calls it.
import os

import numpy as np

import Metrics
import Photograph

# The side of a patch in pixels: a seam or a corner is a few pixels wide, and a patch of 16 still holds enough of the
# reference's noise for it to cancel.
PATCH = 16
# The side of a crop: the patch with the surfaces around it, at full size.
CROP = 192
# How many suspects a comparison lists, and how far, in patches, two of them must be apart, so one fault is one suspect.
COUNT = 10
SPACING = 4
# The least difference that is a suspect: a patch whose light is within a quarter of the reference's is not one.
LEAST_STOPS = np.log2(1.25)
# The part of a patch that must be outside the sky for the patch to count.
USABLE_PART = 0.5


def find(magic_light, reference_light, usable, floor, count=COUNT, patch=PATCH, spacing=SPACING):
    """The suspects, the worst first: each one's centre in pixels, its mean light in Magic and in the reference, and
    Magic's light over the reference's. The floor is added to both lights before the ratio, so a pixel that both leave
    near black is no suspect, but light where the reference holds almost none is."""
    part = patch_means(usable.astype(np.float64), patch)
    magic = patch_means(magic_light * usable, patch) / np.maximum(part, 1e-9)
    reference = patch_means(reference_light * usable, patch) / np.maximum(part, 1e-9)
    stops = np.log2((magic + floor) / (reference + floor))
    score = np.where(part >= USABLE_PART, np.abs(stops), 0)
    return [{'x': (column + 0.5) * patch, 'y': (row + 0.5) * patch, 'magicNits': float(magic[row, column]),
             'referenceNits': float(reference[row, column]), 'ratio': float(2 ** stops[row, column])}
            for row, column in pick(score, LEAST_STOPS, count, spacing)]


def patch_means(picture, patch=PATCH):
    """The mean of each patch of patch by patch pixels, of a picture with one value or three at each pixel."""
    height, width = picture.shape[:2]
    rows, columns = height // patch, width // patch
    cut = picture[:rows * patch, :columns * patch]
    return cut.reshape(rows, patch, columns, patch, *picture.shape[2:]).mean(axis=(1, 3))


def pick(score, least, count=COUNT, spacing=SPACING):
    """The row and column of the patches with the highest score, the highest first: count of them or fewer, each at
    least least, and each spacing patches or more from every one before it, so one fault is one suspect."""
    columns = score.shape[1]
    found = []
    for index in np.argsort(score, axis=None)[::-1]:
        row, column = divmod(int(index), columns)
        if score[row, column] < least or len(found) == count:
            break
        if all(max(abs(row - r), abs(column - c)) >= spacing for r, c in found):
            found.append((row, column))
    return found


def ratio_colours(magic_light, reference_light):
    """The ratio map's colours: grey-green is the same light, red brighter than the reference, blue darker, full at 8
    times."""
    stops = np.clip(np.log2(np.maximum(magic_light, 1e-6) / np.maximum(reference_light, 1e-6)) / 3, -1, 1)
    return np.dstack([0.5 + 0.5 * stops, 0.5 - 0.5 * np.abs(stops), 0.5 - 0.5 * stops])


def write(out, suspects, magic, reference, folder='suspects', what='Magic left, Cycles right', patch=PATCH,
          crop=CROP):
    """Writes each suspect as two pictures in the folder under out: Magic beside the reference at the exposure of the
    crop's own light, and the ratio map of the same crop. A yellow box marks the patch, and what names the two halves
    in each caption. Returns the pictures for the report, with paths under out."""
    os.makedirs(os.path.join(out, folder), exist_ok=True)
    height, width = magic.shape[:2]
    pictures = []
    for number, each in enumerate(suspects, 1):
        left = int(np.clip(each['x'] - crop / 2, 0, width - crop))
        top = int(np.clip(each['y'] - crop / 2, 0, height - crop))
        m = magic[top:top + crop, left:left + crop]
        r = reference[top:top + crop, left:left + crop]
        light = np.maximum(Metrics.luminance(m), Metrics.luminance(r))
        exposure = Photograph.exposure_for(light[light > 0]) if np.any(light > 0) else 1.0
        pair = np.concatenate([m, np.full((crop, 4, 3), 1e6), r], axis=1)
        graded = Photograph.grade(pair, exposure)
        box = (int(each['x'] - patch / 2) - left, int(each['y'] - patch / 2) - top)
        for x0 in (box[0], box[0] + crop + 4):
            mark(graded, x0, box[1], patch, 1.0)
        name = f'{number:02}'
        Photograph.write_photograph(os.path.join(out, folder, f'{name}.png'), graded)
        colours = ratio_colours(Metrics.luminance(m), Metrics.luminance(r))
        mark(colours, box[0], box[1], patch, 1.0)
        Photograph.write_png(os.path.join(out, folder, f'{name}-ratio.png'), colours)
        where = f'x {each["x"] / width:.2f}, y {each["y"] / height:.2f}'
        caption = (f'suspect {number}: Magic {each["magicNits"]:.3g}, Cycles {each["referenceNits"]:.3g}, '
                   f'x{each["ratio"]:.2f}, at {where}. {what}, at this crop\'s exposure')
        pictures += [{'file': f'{folder}/{name}.png', 'caption': caption},
                     {'file': f'{folder}/{name}-ratio.png', 'caption': f'suspect {number}: the ratio map'}]
        each['crop'] = f'{folder}/{name}.png'
    return pictures


def mark(picture, x, y, size, value):
    """Draws the outline of a square of the given size, one pixel wide, in yellow."""
    height, width = picture.shape[:2]
    x0, y0 = max(x, 0), max(y, 0)
    x1, y1 = min(x + size, width) - 1, min(y + size, height) - 1
    if x1 <= x0 or y1 <= y0:
        return
    yellow = np.array([value, value, 0])
    picture[y0, x0:x1 + 1] = yellow
    picture[y1, x0:x1 + 1] = yellow
    picture[y0:y1 + 1, x0] = yellow
    picture[y0:y1 + 1, x1] = yellow


def print_table(suspects, width, height):
    print(f'{"suspect":<8} {"x":>5} {"y":>5} {"magic nits":>11} {"cycles nits":>11} {"magic/ref":>9}')
    for number, each in enumerate(suspects, 1):
        print(f'{number:<8} {each["x"] / width:5.2f} {each["y"] / height:5.2f} {each["magicNits"]:11.4g} '
              f'{each["referenceNits"]:11.4g} {each["ratio"]:9.2f}')
