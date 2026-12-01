# Upscaling

This gem draws the world at a smaller size and upscales each view to its output size. It is a port of AMD FidelityFX
Super Resolution 2.2 (FSR2).

## What it does

- Each frame, it moves the projection of each view by a part of a pixel, along FSR2's Halton sequence. The length of
  the sequence comes from the quality mode.
- It asks the views to draw at the size of the quality mode, and it gives the materials FSR2's mip bias:
  log2(render size / output size) - 1.
- For each view, it runs FSR2's passes on the lit picture, the depth and the motion vectors: the luminance pyramid
  and the auto exposure, the reconstruction of the previous depth, the depth clip, the locks of thin features, the
  accumulation at the output size, and the RCAS sharpening.
- A view that has no history, such as a new view or a view after a cut, starts again from its lit picture.

The upscaled picture goes to the post effects, at the view's output size.

## How to use it

Upscaling is off by default: the samples list `TemporalAntiAliasing`. To upscale a project:

1. Remove `TemporalAntiAliasing` from the `gems` of the project.
2. Add `Upscaling` to the `gems`, after `ForwardRendering`.

Do not add `TemporalAntiAliasing` and `Upscaling` to one project. Both make the jitter and the resolved picture.

## Settings

| Setting | Default | What it does |
| --- | --- | --- |
| `Upscaling.Quality` | `Quality` | The quality mode: `Quality` (1.5 times smaller), `Balanced` (1.7), `Performance` (2) or `UltraPerformance` (3). |
| `Upscaling.Sharpness` | `0.8` | The RCAS sharpening, 0 to 1. 0 is the least sharpening and 1 is the most. |

## Limits

- Each surface must write correct motion vectors. A surface without them leaves a trail.
- Magic gives FSR2 no reactive mask and no transparency mask. So a transparent surface or a particle can smear.
- The RCAS sharpening always runs. Sharpness 0 gives the least sharpening, not none.
