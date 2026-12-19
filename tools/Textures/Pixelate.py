"""Makes the sample textures into pixel textures: each one 128 texels across, read with nearest filtering.

Run it from any folder with a Python that has numpy and Pillow (tools/Textures/requirements.txt):

    python tools/Textures/Pixelate.py <texture file> ...

For each file, it does these steps:

1. It averages each block of texels into one texel, until the texture is 128 texels across. A colour map is
   averaged in linear light, a normal map as unit vectors, and a mask such as an ORM map as it is.
2. It writes the result as a PNG beside its .meta file. A JPEG becomes a PNG with the same .meta, so that its id
   does not change. A JPEG would put the blocks of its compression into the sharp texels.
3. It sets "filter": "nearest" in the .meta file.

A file that is 128 texels across or less is not scaled again, so a second run changes nothing.
"""
import json
import os
import subprocess
import sys

import numpy as np
from PIL import Image

SIZE = 128


def to_linear(srgb):
    return np.where(srgb <= 0.04045, srgb / 12.92, ((srgb + 0.055) / 1.055) ** 2.4)


def to_srgb(linear):
    linear = np.clip(linear, 0, 1)
    return np.where(linear <= 0.0031308, linear * 12.92, 1.055 * linear ** (1 / 2.4) - 0.055)


def average(values, factor):
    """The mean of each block of factor x factor texels."""
    height, width, channels = values.shape
    return values.reshape(height // factor, factor, width // factor, factor, channels).mean((1, 3))


def pixelate(path):
    meta_path = path + '.meta'
    with open(meta_path, encoding='utf-8') as file:
        meta = json.load(file)
    usage = meta.get('usage', 'color')

    image = Image.open(path)
    has_alpha = image.mode in ('RGBA', 'LA')
    texels = np.asarray(image.convert('RGBA' if has_alpha else 'RGB'), dtype=np.float64) / 255
    factor = max(1, texels.shape[1] // SIZE)
    if factor > 1:
        if usage == 'normal':
            vectors = average(texels[..., :3] * 2 - 1, factor)
            vectors /= np.maximum(np.linalg.norm(vectors, axis=2, keepdims=True), 1e-9)
            texels = vectors * 0.5 + 0.5
        elif usage == 'color':
            colour = to_srgb(average(to_linear(texels[..., :3]), factor))
            texels = np.dstack([colour, average(texels[..., 3:], factor)]) if has_alpha else colour
        else:
            texels = average(texels, factor)

    target = os.path.splitext(path)[0] + '.png'
    if target != path:
        # The file and its .meta keep their history in git under the new names.
        subprocess.run(['git', 'mv', path, target], check=True)
        subprocess.run(['git', 'mv', meta_path, target + '.meta'], check=True)
        meta_path = target + '.meta'
    Image.fromarray(np.round(texels * 255).astype(np.uint8)).save(target, optimize=True)

    meta['filter'] = 'nearest'
    with open(meta_path, 'w', encoding='utf-8', newline='\n') as file:
        json.dump(meta, file, indent=4)
        file.write('\n')
    print(f'{target}: {texels.shape[1]} x {texels.shape[0]}, {usage}')


if __name__ == '__main__':
    for argument in sys.argv[1:]:
        pixelate(os.path.abspath(argument))
