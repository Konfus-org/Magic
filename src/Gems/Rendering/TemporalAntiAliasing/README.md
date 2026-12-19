# TemporalAntiAliasing

This gem removes the jagged edges and the flicker of each view, and upscales each view from a smaller picture. It
is a port of Bevy's temporal anti-aliasing (`bevy_anti_alias/src/taa`, Bevy v0.20.1), with the upscaling of
Filament's TAA.

## What it does

- Each frame, it moves the projection of each view by a part of a pixel. The offset comes from the Halton sequence
  (2, 3). The sequence starts again after 8 points for each pixel of the output in a pixel drawn, as Filament's
  `HALTON_23_SCALED` pattern: 32 points at the default upscaling of 2.
- It asks the views to draw `Upscaling` times smaller than their output on each axis. At 1.5 they shade 44 % of the
  pixels, at the default 2 they shade 25 %. It gives the materials Bevy's mip bias of -1, less log2 of `Upscaling`
  for the smaller picture.
- For each pixel of the output, it makes the current sample from the 3 by 3 pixels drawn around it. Each has the
  Lanczos-2 weight of its distance from the output pixel, with the jitter. A sample that is far from the pixel
  blends in less. This is Filament's upscaling.
- For each view, it blends the lit picture with the view's history. It finds the history of each pixel with the
  motion, at the nearest depth of 5 samples.
- It clips the history to the colour variance of the pixel's 3 by 3 neighbours, in YCoCg, after a reversible
  tonemap. So a bright pixel does not leave a halo or a trail.
- It counts the frames in the history of each pixel, as the temporal accumulation of Falcor's SVGF pass does. A
  pixel that came into view at an edge of the picture holds the mean of its frames, so its noise goes in a few
  frames. A pixel that an object uncovers takes the count of what covered it: the depth and normal test of Falcor's
  pass, which starts such a count again, is not ported.
- A view that has no history, such as a new view or a view after a cut, starts again from its lit picture.

The resolved picture goes to the post effects, at the view's output size.

## How to use it

Add `TemporalAntiAliasing` to the `gems` of the project. With the gem, `View.RenderScale` has no effect.

## Settings

`TemporalAntiAliasingSettings`, category `TemporalAntiAliasing`: `Upscaling` (2), how much smaller than its output
each view draws on each axis, 1 or more. A larger value costs less and gives a softer picture.

## Limits

- A still picture is a little softer than a picture drawn at the full size.
- Each surface must write its correct motion. A surface without it leaves a trail.
- A transparent surface writes no depth and no motion, so its history can smear.
