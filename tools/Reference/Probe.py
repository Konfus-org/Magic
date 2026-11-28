# Prints the light of an HDR picture at a pixel, over a region or at a named point of a view, in nits, with no
# Blender scene: a Cycles reference or its passes (EXR), or a frame that Magic wrote (PFM). Run it with Blender's own
# Python, which holds OpenEXR and numpy:
#   "<Blender>/<version>/python/bin/python.exe" tools/Reference/Probe.py <picture> --pixel 800 450
#   ... <picture> --region 760 420 840 480
#   ... <picture> --point carpet --view cabin-room --hour 12
#   ... References/cabin-room-12-passes.exr --pass "Diffuse Indirect" --point carpet --view cabin-room --hour 12
# A named point is read over the same patch that tools/Reference/Compare.py reads it over, at the pose that the view's
# reference was rendered at, from the manifest of the references. A Cycles picture is in W/sr/m2, and it prints that
# times Metrics.NITS_PER_WATT, as every tool here does. A passes file holds no Combined pass, so it needs --pass.
import argparse
import json
import os
import sys

import numpy as np
import OpenEXR

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import Camera  # noqa: E402
import Metrics  # noqa: E402
import Settings  # noqa: E402

MANIFEST = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'References', 'manifest.json')


def read(path, pass_name):
    """The picture's light in nits, top row first, as rows by columns by RGB."""
    if path.lower().endswith('.pfm'):
        return Metrics.read_pfm(path)
    parts = {part.name().rpartition('.')[2]: part for part in OpenEXR.File(path, separate_channels=True).parts}
    if pass_name is None:
        pass_name = 'Combined' if 'Combined' in parts or len(parts) > 1 else next(iter(parts))
    if pass_name not in parts:
        raise SystemExit(f'{path} holds no pass {pass_name!r}; it holds {", ".join(sorted(parts))}.')
    channels = {name.rpartition('.')[2]: channel.pixels for name, channel in parts[pass_name].channels.items()}
    order = [c for c in 'RGB' if c in channels] or [c for c in 'XYZ' if c in channels] or sorted(channels)
    picture = np.dstack([channels[c] for c in order]).astype(np.float64)
    if picture.shape[2] == 1:
        picture = np.repeat(picture, 3, axis=2)
    return picture * Metrics.NITS_PER_WATT


def show(what, rgb):
    print(f'{what:<34} {float(Metrics.luminance(rgb)):11.5g} nits   rgb {rgb[0]:.5g} {rgb[1]:.5g} {rgb[2]:.5g}')


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('picture', help='An EXR that Cycles wrote, or a PFM that Magic wrote.')
    parser.add_argument('--pass', dest='pass_name', help='The pass of an EXR of passes, as "Diffuse Indirect".')
    parser.add_argument('--pixel', nargs=2, type=int, metavar=('X', 'Y'), help='One pixel, from the top left.')
    parser.add_argument('--region', nargs=4, type=int, metavar=('X0', 'Y0', 'X1', 'Y1'),
                        help='The mean over the pixels from X0, Y0 up to but not with X1, Y1.')
    parser.add_argument('--point', help='A point of the view, by its name in ReferenceViews.json; "all" for each.')
    parser.add_argument('--view', help='The view of --point.')
    parser.add_argument('--hour', type=float, help="The hour of the view's reference, whose pose --point reads.")
    args = parser.parse_args()

    picture = read(args.picture, args.pass_name)
    height, width = picture.shape[:2]
    if args.pixel:
        x, y = args.pixel
        if not (0 <= x < width and 0 <= y < height):
            raise SystemExit(f'The picture is {width} by {height}: --pixel is outside it.')
        show(f'pixel {x} {y}', picture[y, x])
    if args.region:
        x0, y0, x1, y1 = args.region
        region = picture[max(y0, 0):min(y1, height), max(x0, 0):min(x1, width)]
        if region.size == 0:
            raise SystemExit(f'The picture is {width} by {height}: --region holds none of it.')
        show(f'region {x0} {y0} {x1} {y1}', region.reshape(-1, 3).mean(axis=0))
    if args.point:
        if not (args.view and args.hour is not None):
            raise SystemExit('--point needs --view and --hour, whose reference gives the pose.')
        view = Settings.view(args.view)
        with open(MANIFEST, encoding='utf-8') as f:
            entry = json.load(f).get(f'{args.view}-{args.hour:g}')
        if entry is None:
            raise SystemExit(f'The manifest holds no reference {args.view}-{args.hour:g}.')
        pose = entry['pose']['position'] + entry['pose']['rotation']
        points = view['points'] if args.point == 'all' else [p for p in view['points'] if p['name'] == args.point]
        if not points:
            raise SystemExit(f'The view {args.view} has no point {args.point!r}.')
        for point in points:
            x, y = Camera.project(view, pose, point, width, height)
            show(point['name'], Camera.patch(picture, x, y, width, height))
    if not (args.pixel or args.region or args.point):
        show('mean of the picture', picture.reshape(-1, 3).mean(axis=0))


if __name__ == '__main__':
    main()
