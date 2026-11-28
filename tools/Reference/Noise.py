# The noise maps of a comparison and their suspects: where Magic's picture moves from frame to frame, and where it
# holds grain that the reference does not. Grain of one or two pixels disappears when a whole picture is scaled down,
# and one still frame shows no flicker at all, so each map ranks its worst patches and writes each one as a crop at
# twice the size, each pixel drawn as 2 by 2. tools/Reference/Compare.py calls it.
# - Temporal noise: the spread of each pixel over the still frames, over its mean, which is what the flicker row
#   averages over the picture. It shows flicker and crawl.
# - Spatial noise: the fine detail of Magic's light over its albedo, less the same of the reference's light over its
#   diffuse colour, on flat surfaces. Dividing by the albedo keeps a texture from counting as grain, and taking the
#   reference's detail away keeps its own sample noise from counting. The pixels near an edge of Magic's albedo or
#   normals are left out: the reference is denoised and drawn softer, so its edges are not Magic's, and a sharp edge
#   is not grain.
import os

import numpy as np

import Metrics
import Photograph
import Suspects

# The side of a crop in the picture's pixels, and how many times larger it is drawn.
CROP = 96
ZOOM = 2
# The pixels on each side of a pixel that the fine detail is measured against: the detail is how far a pixel stands
# from the mean of the 5 by 5 pixels about it.
DETAIL_RADIUS = 2
# How far apart, in pixels, the two pictures may draw the same edge, and how far from an edge a pixel must be to count.
EDGE_SHIFT = 2
# An edge: where the albedo stands this part from the mean about it, or the normal turns this far from it.
EDGE_ALBEDO = 0.15
EDGE_COSINE = np.cos(np.radians(10))
# The least albedo, as a luminance, that light is divided by. Under it, a pixel's detail is not measured.
LEAST_ALBEDO = 0.02
# The least score of a suspect: a patch that moves less than this part of its light from frame to frame, or holds this
# much more fine detail than the reference, is not one.
LEAST_SPREAD = 0.05
LEAST_GRAIN = 0.05
# The score that the maps draw as white.
FULL_SPREAD = 0.5
FULL_GRAIN = 0.5


def box_mean(picture, radius):
    """The mean of the (2 radius + 1) square of pixels about each pixel, with the edge pixels repeated past the edge."""
    size = 2 * radius + 1
    padded = np.pad(picture, radius, mode='edge')
    summed = np.pad(padded.cumsum(axis=0).cumsum(axis=1), ((1, 0), (1, 0)))
    height, width = picture.shape
    return (summed[size:size + height, size:size + width] - summed[:height, size:size + width]
            - summed[size:size + height, :width] + summed[:height, :width]) / size ** 2


def temporal(frames_light, usable, floor):
    """Each pixel's standard deviation over the still frames, over its mean. A pixel darker than the floor is held at
    the floor, so a dark pixel that moves by a little does not lead the map."""
    stack = np.stack(frames_light)
    spread = stack.std(axis=0) / np.maximum(stack.mean(axis=0), floor)
    return np.where(usable, spread, 0)


def detail(light, albedo, known):
    """How far each pixel's light over its albedo stands from the mean of the pixels about it, as a part of that
    mean, where the albedo is known."""
    shade = light / np.maximum(albedo, LEAST_ALBEDO)
    around = box_mean(shade, DETAIL_RADIUS)
    return np.where(known, np.abs(shade - around) / np.maximum(around, 1e-9), 0)


def largest_near(picture, radius):
    """The largest value within radius pixels of each pixel, along both axes."""
    padded = np.pad(picture, radius, mode='edge')
    height, width = picture.shape
    size = 2 * radius + 1
    return np.max([padded[dy:dy + height, dx:dx + width] for dy in range(size) for dx in range(size)], axis=0)


def flat(albedo, normal):
    """Where a surface is flat: no edge of the albedo or of the normals within EDGE_SHIFT pixels."""
    around = box_mean(albedo, DETAIL_RADIUS)
    edge = np.abs(albedo - around) > EDGE_ALBEDO * np.maximum(around, LEAST_ALBEDO)
    mean = np.dstack([box_mean(normal[..., axis], DETAIL_RADIUS) for axis in range(3)])
    mean /= np.maximum(np.linalg.norm(mean, axis=2, keepdims=True), 1e-9)
    edge |= np.sum(normal * mean, axis=2) < EDGE_COSINE
    return largest_near(edge.astype(np.float64), EDGE_SHIFT) == 0


def spatial(magic_light, magic_albedo, reference_light, reference_albedo, known):
    """Magic's fine detail less the reference's, each first averaged over the same window, so a single bright pixel
    of the reference's sample noise does not cancel a patch of Magic's grain pixel by pixel. The reference's detail is
    the largest within EDGE_SHIFT pixels, so an edge or a texture that the two pictures draw a pixel apart cancels."""
    known = known & (magic_albedo > LEAST_ALBEDO) & (reference_albedo > LEAST_ALBEDO)
    magic = box_mean(detail(magic_light, magic_albedo, known), DETAIL_RADIUS)
    reference = largest_near(box_mean(detail(reference_light, reference_albedo, known), DETAIL_RADIUS), EDGE_SHIFT)
    return np.where(known, magic - reference, 0), known


def find(score, usable, least):
    """The patches of the highest score over the usable pixels, the highest first: each one's centre in pixels and
    its score."""
    part = Suspects.patch_means(usable.astype(np.float64))
    means = Suspects.patch_means(score * usable) / np.maximum(part, 1e-9)
    means = np.where(part >= Suspects.USABLE_PART, means, 0)
    return [{'x': (column + 0.5) * Suspects.PATCH, 'y': (row + 0.5) * Suspects.PATCH,
             'score': float(means[row, column])} for row, column in Suspects.pick(means, least)]


def zoomed(picture):
    return np.repeat(np.repeat(picture, ZOOM, axis=0), ZOOM, axis=1)


def write(out, folder, suspects, halves, score, full, what):
    """Writes each suspect as two crops at ZOOM times the size: the halves side by side at the exposure of the crop's
    own light, and the score map of the same crop in grey, white at full. A yellow box marks the patch. Returns the
    pictures for the report."""
    os.makedirs(os.path.join(out, folder), exist_ok=True)
    height, width = score.shape
    pictures = []
    for number, each in enumerate(suspects, 1):
        left = int(np.clip(each['x'] - CROP / 2, 0, width - CROP))
        top = int(np.clip(each['y'] - CROP / 2, 0, height - CROP))
        crops = [half[top:top + CROP, left:left + CROP] for half in halves]
        light = np.maximum(Metrics.luminance(crops[0]), Metrics.luminance(crops[1]))
        exposure = Photograph.exposure_for(light[light > 0]) if np.any(light > 0) else 1.0
        gap = np.full((CROP, 2, 3), 1e6)
        row = zoomed(Photograph.grade(np.concatenate([crops[0], gap, crops[1]], axis=1), exposure))
        grey = zoomed(np.dstack([np.clip(score[top:top + CROP, left:left + CROP] / full, 0, 1)] * 3))
        box = [(int(each[axis] - Suspects.PATCH / 2) - corner) * ZOOM for axis, corner in (('x', left), ('y', top))]
        size = Suspects.PATCH * ZOOM
        for x in (box[0], box[0] + (CROP + 2) * ZOOM):
            Suspects.mark(row, x, box[1], size, 1.0)
        Suspects.mark(grey, box[0], box[1], size, 1.0)
        name = f'{number:02}'
        Photograph.write_photograph(os.path.join(out, folder, f'{name}.png'), row)
        Photograph.write_png(os.path.join(out, folder, f'{name}-map.png'), grey)
        caption = (f'{folder} suspect {number}: {each["score"]:.3g}, at x {each["x"] / width:.2f}, '
                   f'y {each["y"] / height:.2f}. {what}, at twice the size')
        pictures += [{'file': f'{folder}/{name}.png', 'caption': caption},
                     {'file': f'{folder}/{name}-map.png', 'caption': f'{folder} suspect {number}: the map'}]
        each['crop'] = f'{folder}/{name}.png'
    return pictures


def write_map(out, name, score, full, caption):
    Photograph.write_png(os.path.join(out, name), np.dstack([np.clip(score / full, 0, 1)] * 3))
    return [{'file': name, 'caption': caption}]


def print_table(title, suspects, width, height):
    print(f'{title:<16} {"x":>5} {"y":>5} {"score":>9}')
    for number, each in enumerate(suspects, 1):
        print(f'{number:<16} {each["x"] / width:5.2f} {each["y"] / height:5.2f} {each["score"]:9.3g}')


def compare(out, frames, reference, usable, floor, surfaces=None):
    """The rows and the pictures of both maps. frames are Magic's still frames, and surfaces holds Magic's albedo and
    normals and the reference's diffuse colour, from the term comparison: without them, the spatial map is not
    made."""
    height, width = reference.shape[:2]
    frames_light = [Metrics.luminance(frame) for frame in frames]
    magic = np.mean(frames, axis=0)
    rows, pictures = [], []

    spread = temporal(frames_light, usable, floor)
    found = find(spread, usable, LEAST_SPREAD)
    print_table('flicker suspect', found, width, height)
    rows.append({'name': 'flicker map 99th', 'value': float(np.percentile(spread[usable], 99)),
                 'limit': 'noiseFlickerHigh'})
    pictures += write_map(out, 'flicker.png', spread, FULL_SPREAD,
                          'how much each pixel moves over the still frames, over its mean: white at half')
    pictures += write(out, 'flicker', found, [frames[0], frames[-1]], spread, FULL_SPREAD,
                      "Magic's first still frame on the left, its last on the right")

    if surfaces is not None:
        magic_albedo = Metrics.luminance(surfaces['albedo'])
        grain, known = spatial(Metrics.luminance(magic), magic_albedo, Metrics.luminance(reference),
                               Metrics.luminance(surfaces['referenceAlbedo']),
                               usable & flat(magic_albedo, surfaces['normal']))
        if known.any():
            found = find(np.maximum(grain, 0), known, LEAST_GRAIN)
            print_table('grain suspect', found, width, height)
            rows.append({'name': 'grain excess 99th', 'value': float(np.percentile(grain[known], 99)),
                         'limit': 'noiseGrainHigh'})
            pictures += write_map(out, 'grain.png', np.maximum(grain, 0), FULL_GRAIN,
                                  "the fine detail Magic holds over the reference's, past the albedo: white at half")
            pictures += write(out, 'grain', found, [magic, reference], np.maximum(grain, 0), FULL_GRAIN,
                              'Magic on the left, Cycles on the right')
    print(f'noise      {os.path.join(out, "flicker")}')
    return rows, pictures
