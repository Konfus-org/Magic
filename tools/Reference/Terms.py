# Compares Magic's terms with the Cycles passes of the same view and hour, one term at a time, so that a right total
# cannot hide two wrong terms. tools/Reference/Compare.py calls it with --terms and --passes.
# - The albedo: Magic's Albedo debug view against the Diffuse Color pass of Cycles, where that pass holds a colour: it
#   is black on a metal and on a part that only glows. It holds no noise, so its rows are near exact.
# - The normals: Magic's Normal debug view against the Normal pass of Cycles, as the angle between the two.
# - The indirect diffuse light: Magic's IndirectDiffuse view shows what a white diffuse surface reflects of the light
#   that reaches it indirectly. Cycles' Diffuse Indirect pass holds the same: Cycles multiplies the light passes by
#   the Diffuse Color pass only to make the picture. A leak shows here as light where the reference holds none.
#   Cycles counts the light of the sky as direct light, and Magic traces it with the indirect light, so where a surface
#   sees the sky Magic's term holds more, bluer light than the reference's. Outside, such as the snow seen through an
#   open window, that is many times the reference's, and those patches lead the suspects. The rows do not take it out.
#   The rows and the crops judge the term's contrast: Magic's term is divided by its own median patch ratio first.
# The passes are read with OpenEXR, which Blender's Python holds, and need no scene.
import os

import numpy as np
import OpenEXR

import Camera
import Metrics
import Noise
import Photograph
import Suspects

# The passes that a passes file keeps: the light of each kind, the colours that the picture multiplies them by, and the
# normals. Blender writes more, such as the depth, which no row reads.
KEPT = ('Diffuse Direct', 'Diffuse Indirect', 'Diffuse Color', 'Glossy Direct', 'Glossy Indirect', 'Glossy Color',
        'Transmission Color', 'Emission', 'Normal')
# The least transmission colour, as a luminance, at which a pixel is seen through glass. Cycles puts all the light of
# what is behind the glass in its transmission passes, and Magic's views show the surface behind it, so no term
# compares there.
LEAST_GLASS = 0.05
# The least diffuse colour, as a luminance, at which a surface reflects enough diffuse light for its indirect term to
# count. Under it, such as on a metal, glass or a black surface, the term adds almost nothing to the picture.
LEAST_DIFFUSE = 0.02
# The part of the reference's median indirect light that is added to both sides of a ratio, so that a patch that both
# leave near black is no fault, but light where the reference holds almost none is.
FLOOR = 0.01
# The albedo that is added to both sides of an albedo suspect's ratio, so a black surface against a near black one is
# no suspect.
ALBEDO_FLOOR = 0.05


def read_passes(path):
    """Every pass of a multilayer EXR that tools/Reference/BuildScene.py wrote, by its pass name, such as
    'Diffuse Indirect', top row first, as floats. Blender writes each pass as a part of its own, whose channels are
    named <layer>.<pass>.<component>. A pass with one channel holds the shape (height, width, 1)."""
    pictures = {}
    for part in OpenEXR.File(path, separate_channels=True).parts:
        components = {name.rpartition('.')[2]: channel.pixels.astype(np.float64)
                      for name, channel in part.channels.items()}
        order = [c for c in 'RGB' if c in components] or [c for c in 'XYZ' if c in components] or sorted(components)
        pictures[part.name().rpartition('.')[2]] = np.dstack([components[c] for c in order])
    return pictures


def keep_passes(path):
    """Writes the passes file again with the passes of KEPT alone, each channel in half floats, as the reference is:
    a third of the size of what Blender writes."""
    parts = []
    for part in OpenEXR.File(path, separate_channels=True).parts:
        if part.name().rpartition('.')[2] in KEPT:
            channels = {name: OpenEXR.Channel(name, channel.pixels.astype(np.float16))
                        for name, channel in part.channels.items()}
            parts.append(OpenEXR.Part(part.header, channels, part.name()))
    OpenEXR.File(parts).write(path)


def magic_albedo(png):
    """The linear albedo from a screen picture of Magic's Albedo view, which encodes it for the screen with the sRGB
    curve. A PNG's pixels come in as they are stored, so the curve is undone here."""
    encoded = Photograph.read_image(png, 'Non-Color')
    return np.where(encoded <= 0.04045, encoded / 12.92, ((encoded + 0.055) / 1.055) ** 2.4)


def magic_normal(png):
    """World normals from a screen picture of Magic's Normal view, which shows each axis from -1 to 1 as 0 to 1."""
    normal = Photograph.read_image(png, 'Non-Color') * 2 - 1
    return normal / np.maximum(np.linalg.norm(normal, axis=2, keepdims=True), 1e-9)


def cycles_normal(normal):
    """The Normal pass of Cycles in Magic's axes: Blender's z is Magic's y (tools/Reference/BuildScene.py,
    place_camera)."""
    normal = normal[..., [0, 2, 1]]
    return normal / np.maximum(np.linalg.norm(normal, axis=2, keepdims=True), 1e-9)


def albedo_rows(magic, reference, surface):
    """How far Magic's albedo is from the reference's, over the patches that are all surface: the brightness as a
    part of the reference's, and the colour as the largest change of r/g or b/g."""
    # Over the patches of the picture's patch rows, not the larger patches of the suspects.
    whole = Suspects.patch_means(surface.astype(np.float64), Metrics.PATCH) >= 1
    m, r = Suspects.patch_means(magic, Metrics.PATCH)[whole], Suspects.patch_means(reference, Metrics.PATCH)[whole]
    bright = np.abs(Metrics.luminance(m) / np.maximum(Metrics.luminance(r), 1e-6) - 1)
    g_m, g_r = np.maximum(m[:, 1], 1e-6), np.maximum(r[:, 1], 1e-6)
    colour = np.maximum(np.abs((m[:, 0] / g_m) / np.maximum(r[:, 0] / g_r, 1e-6) - 1),
                        np.abs((m[:, 2] / g_m) / np.maximum(r[:, 2] / g_r, 1e-6) - 1))
    return [
        {'name': 'albedo off, median', 'value': float(np.median(bright)), 'limit': 'termAlbedoMedian'},
        {'name': 'albedo off, 90th', 'value': float(np.percentile(bright, 90)), 'limit': 'termAlbedoHigh'},
        {'name': 'albedo colour off, median', 'value': float(np.median(colour)), 'limit': 'termAlbedoColour'},
    ]


def normal_rows(magic, reference, surface):
    """The angle in degrees between Magic's normal and the reference's, over the pixels of a surface."""
    cosine = np.clip(np.sum(magic * reference, axis=2), -1, 1)
    degrees = np.degrees(np.arccos(cosine))[surface]
    return [
        {'name': 'normal off, median degrees', 'value': float(np.median(degrees)), 'limit': 'termNormalMedian'},
        {'name': 'normal off, 90th degrees', 'value': float(np.percentile(degrees, 90)), 'limit': 'termNormalHigh'},
    ], np.degrees(np.arccos(cosine))


def indirect_reference(passes):
    """The light that reaches each surface indirectly in the reference, as a white diffuse surface reflects it, which
    is the Diffuse Indirect pass, and where it counts: where the diffuse colour is not near black."""
    known = Metrics.luminance(passes['Diffuse Color']) > LEAST_DIFFUSE
    return passes['Diffuse Indirect'] * Metrics.NITS_PER_WATT, known


def indirect_rows(view, pose, magic, reference, known, floor):
    """The rows of Magic's indirect diffuse light against the reference's, and Magic's light as they read it. The rows
    judge how the light is spread, not how bright it is: Magic's light is first divided by its median patch ratio,
    which prints as information alone. Then the 10th and 90th percentile of the patch ratios, and one row for each
    point of the view: Magic's indirect light there over the reference's, with the floor added to both, so a point that
    the reference leaves dark and Magic lights reads as a large ratio. A view whose reference holds no indirect light
    to divide by, such as a sealed room, keeps Magic's light as it is."""
    height, width = magic.shape[:2]
    magic_light, reference_light = Metrics.luminance(magic), Metrics.luminance(reference)
    lit = known & (reference_light > floor)
    patches = Metrics.patch_ratios(np.maximum(magic_light, 1e-6), np.maximum(reference_light, 1e-6), lit)
    rows = []
    if patches.size:
        median = float(np.median(patches))
        magic = magic / max(median, 1e-9)
        patches = patches / max(median, 1e-9)
        rows += [
            {'name': 'indirect ratio median', 'value': median, 'limit': '',
             'note': 'information: absolute brightness, never judged'},
            {'name': 'indirect ratio 10th, relative', 'value': float(np.percentile(patches, 10)),
             'limit': 'termIndirectRelativeLow'},
            {'name': 'indirect ratio 90th, relative', 'value': float(np.percentile(patches, 90)),
             'limit': 'termIndirectRelativeHigh'},
        ]
    print(f'{"indirect at":<24} {"magic nits":>11} {"cycles nits":>11} {"relative":>9}')
    for point in view['points']:
        x, y = Camera.project(view, pose, point, width, height)
        m = float(Metrics.luminance(Camera.patch(magic, x, y, width, height)))
        r = float(Metrics.luminance(Camera.patch(reference, x, y, width, height)))
        ratio = (m + floor) / (r + floor)
        print(f'{point["name"]:<24} {m:11.4g} {r:11.4g} {ratio:9.2f}')
        rows.append({'name': f'indirect at {point["name"]}, relative', 'value': ratio,
                     'limit': 'termIndirectRelativePoint'})
    return rows, magic


def compare(view, pose, terms, passes_path, out, usable, glass_path=None):
    """The rows and the pictures of each term, and the surfaces that the grain map reads: Magic's albedo and normals
    and the reference's diffuse colour. terms holds Magic's 'indirect' HDR frames and its 'albedo' and
    'normal' screen pictures; usable is where the picture is not the sky; glass_path is the view's mask of the glass
    (tools/Reference/BuildScene.py, write_glass), white where the camera sees glass first."""
    passes = read_passes(passes_path)
    missing = [name for name in ('Diffuse Color', 'Diffuse Indirect', 'Transmission Color', 'Normal')
               if name not in passes]
    if missing:
        raise SystemExit(f'{passes_path} holds no {", ".join(missing)} pass: render it again with '
                         'tools/Scripts/UpdateReferences.ps1 -Passes.')
    rows, pictures = [], []

    albedo = magic_albedo(terms['albedo'])
    reference_albedo = passes['Diffuse Color']
    if albedo.shape != reference_albedo.shape:
        raise SystemExit(f'The albedo is {albedo.shape}, the passes are {reference_albedo.shape}.')
    # Magic's views are black where no surface is drawn, and Cycles' albedo of the sky is the sky's colour. Glass is
    # left out: a glass that bends the light puts it in Cycles' transmission passes, and Magic's own glass, a pane
    # with a clear part, is in the view's mask of the glass.
    glass = Metrics.luminance(passes['Transmission Color']) > LEAST_GLASS
    if glass_path:
        glass |= Photograph.read_image(glass_path, 'Non-Color', channels=1)[..., 0] >= 0.5
    surface = usable & ~glass & (Metrics.luminance(albedo) > 0)
    # Cycles averages the colour and the normal of an edge pixel over what it covers, and Magic's views do not, so
    # the rows leave the pixels near an edge out. The pictures and the suspects keep them.
    normals = magic_normal(terms['normal'])
    flat = surface & Noise.flat(Metrics.luminance(albedo), normals)
    # Cycles' Diffuse Color is black on a metal and on a part that only glows, where Magic's albedo is the base
    # colour, so the albedo is compared only where Cycles holds a diffuse colour.
    diffuse = surface & (Metrics.luminance(reference_albedo) > LEAST_DIFFUSE)
    rows += albedo_rows(albedo, reference_albedo, flat & diffuse)
    pictures += write_term(out, 'albedo', albedo, reference_albedo, diffuse, ALBEDO_FLOOR,
                           'albedo: Magic left, Cycles right')

    normal_list, angle = normal_rows(normals, cycles_normal(passes['Normal']), flat)
    rows += normal_list
    Photograph.write_png(os.path.join(out, 'normal-angle.png'),
                         np.dstack([np.where(surface, np.clip(angle / 30, 0, 1), 0)] * 3))
    pictures.append({'file': 'normal-angle.png',
                     'caption': "the angle between Magic's normal and Cycles': black is none, white 30 degrees"})

    magic_indirect = np.mean([Metrics.read_pfm(path) for path in terms['indirect']], axis=0)
    reference_indirect, known = indirect_reference(passes)
    known &= surface
    floor = max(FLOOR * float(np.median(Metrics.luminance(reference_indirect)[known])) if known.any() else 0, 1e-3)
    indirect, magic_indirect = indirect_rows(view, pose, magic_indirect, reference_indirect, known, floor)
    rows += indirect
    pictures += write_term(out, 'indirect', magic_indirect, reference_indirect, known, floor,
                           'indirect diffuse light: Magic left, Cycles right')
    print(f'terms      {os.path.join(out, "terms")}')
    return rows, pictures, {'albedo': albedo, 'referenceAlbedo': reference_albedo, 'normal': normals}


def write_term(out, term, magic, reference, usable, floor, caption):
    """A term's ratio map and its suspects: the patches where Magic's term and the reference's differ most, each as
    a crop at its own exposure, in out/terms/<term>."""
    magic_light, reference_light = Metrics.luminance(magic), Metrics.luminance(reference)
    # The folder is named with a forward slash, as the report page reads each picture's path.
    folder = f'terms/{term}'
    os.makedirs(os.path.join(out, folder), exist_ok=True)
    colours = Suspects.ratio_colours(np.where(usable, magic_light, 0), np.where(usable, reference_light, 0))
    Photograph.write_png(os.path.join(out, folder, 'ratio.png'), colours)
    found = Suspects.find(magic_light, reference_light, usable, floor)
    print(f'{term} suspects')
    Suspects.print_table(found, magic.shape[1], magic.shape[0])
    pictures = [{'file': f'{folder}/ratio.png',
                 'caption': f'{term}: red is more in Magic than in Cycles, blue less, full at 8 times'}]
    return pictures + Suspects.write(out, found, magic, reference, folder=folder, what=caption)
