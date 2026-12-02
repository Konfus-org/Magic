# TemporalAntiAliasing

This gem removes the jagged edges and the flicker of each view. It is a port of Bevy's temporal anti-aliasing
(`bevy_anti_alias/src/taa`, Bevy v0.20.1).

## What it does

- Each frame, it moves the projection of each view by a part of a pixel. The offset comes from Bevy's sequence of 8
  Halton points.
- It asks the views to draw at their full size, and it gives the materials a mip bias of -1, as Bevy does.
- For each view, it blends the lit picture with the view's history. It finds the history of each pixel with the
  motion vectors, at the nearest depth of 5 samples.
- It clips the history to the colour variance of the pixel's 3 by 3 neighbours, in YCoCg, after a reversible
  tonemap. So a bright pixel does not leave a halo or a trail.
- It counts the frames in the history of each pixel, as the temporal accumulation of Falcor's SVGF pass does. A
  pixel that came into view at an edge of the picture holds the mean of its frames, so its noise goes in a few
  frames. A pixel that an object uncovers takes the count of what covered it: the depth and normal test of Falcor's
  pass, which starts such a count again, is not ported.
- A view that has no history, such as a new view or a view after a cut, starts again from its lit picture.

The resolved picture goes to the post effects, at the view's output size.

## How to use it

Add `TemporalAntiAliasing` to the `gems` of the project, after `ForwardRendering`. Its settings are in
`TemporalAntiAliasingSettings`, and `query TemporalAntiAliasing` lists them.

Do not add `TemporalAntiAliasing` and `Upscaling` to one project. Both make the jitter and the resolved picture.

## Limits

- Each surface must write correct motion vectors. A surface without them leaves a trail.
- A transparent surface writes no depth and no motion, so its history can smear.
