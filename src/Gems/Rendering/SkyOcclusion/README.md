# SkyOcclusion

The SkyOcclusion gem dims the sky's light under what covers a point, such as a roof or a canopy. It is the World
Ambient Occlusion of Assassin's Creed (Wronski, "Assassin's Creed 4: Black Flag: Lighting, Weather and Atmospheric
Effects", Ubisoft, 2014, slides 41 to 43). The talk gives no code, so the gem is written from it.

## How it plugs in

`Renderer` has two steps. Each runs one time for each view.

- `IRender<SkyOcclusionViewInputs, AuxiliaryViews>` takes the `RenderView` and the `GpuWorld`. It returns one
  orthographic view from above, centred on the camera at whole texels. The GPU culling gem culls the opaque and
  masked instances for it, after the views of the shadows. When the map keeps what it drew, the step returns no
  view, and the culling and the draws of the map do not run. A capture view (`RenderView.CaptureOf`) gets no view
  of its own: it reads the map of its camera's view.
- `IRenderFrom<SkyOcclusionInputs>` draws the depth of that view, turns it into heights and blurs them. Then it
  multiplies into the `EnvironmentVisibility` image of the renderer (`SurfaceImages.cs`): for each pixel, the part of
  the sky that the opaque surface sees, in each channel, and the same for each transparency layer. It takes the
  `GBuffer` for the layers.
- `SkyOcclusion/Occlusion.slang` holds the shading of the gem. `get_sky_occlusion` gives a solid point the part of
  the sky that it sees (the next section), and a porous point the height fade of Far Cry 4 (Limits).
- Where the earlier writes of the image, such as the volumes of the `SkyOcclusionEffect`, leave none of the sky's
  light on an opaque surface, the image holds 0 and the gem does not march. It reads them with `graph.ReadEarlier`.
  Its two passes on the image run in a stage of their own (80), after the stage where the other gems write the
  image, so the order of the gems in a project does not change what it reads.
  Without the gem, the image holds what the other gems wrote, or 1: all of the sky reaches each surface.

The deferred shading multiplies the sky's diffuse and specular light by it, and not the light that bounces, as the talk
applies it to the sky's ambient light only.

## The part of the sky that a point sees

A solid point takes the part of the sky that it sees, from 0 to 1:

- A march over the heights of the solid surfaces before the blur goes along 8 fixed directions, out to
  `HORIZON_REACH`. In each direction, the highest surface gives the horizon. This is the sky-view factor of
  xarray-spatial.
- The march, the cover test and the baked horizons do not see porous surfaces. A canopy has holes, so as a cover each
  texel of a leaf was a roof and each gap was open, and the ground under a tree took the print of the leaves in blocks
  of one texel. A canopy high over the ground hides little of its sky, because the sky past its edge is seen under it.
- For a point in the open, the gem bakes the horizons of each texel at the texel's own height when it draws the
  heights (`BakeHorizons.slang`), into two RGBA16F maps. The shading reads them, so such a pixel does not march.
  Measured at the cabin outside in Optimize, the march for each pixel cost 6.8 ms of GPU time a frame, and the baked
  horizons cost 1.4 ms.
- XeGTAO's slice integral weights the sky over each horizon by the normal of the surface. The sum is divided by the
  same sum with no horizon, so a wall with open ground before it sees all of its sky.
- The cover test reads the solid heights before the blur at the four texels around a point. A texel more than
  `UNDER_BIAS` over the point starts to cover it, and a texel 2 x `UNDER_BIAS` over it covers it fully.
- A point under a cover takes the cover as a thin sheet and marches for itself, to find the edge of the sheet. It
  sees the sky between the far horizon and the edge of the sheet. So the ground under an eave, and the wall below
  it, see the sky past the eave.
- A cover that does not end within `HORIZON_REACH` hides the sky.
- A surface that faces up and slopes, such as a roof or a hill, is not a cover of its own points: the cover test
  holds each texel against the height of the surface's plane at the texel. Such a point reads the baked horizons
  and does not march.
- A direction that the surface faces away from gives no sky, so it does not march. For a wall, that is 3 to 5 of
  the 8 directions.
- The slice integral takes the cosines and the sines of its angles from the normal and the tangents with algebra.
- The directions are fixed, so the result has no noise and needs no history.
- The march runs at half the size of the view, in a compute pass after the prepass (`ScreenVisibility.slang`): one
  texel for each 2 by 2 pixels, with the normal of the surface made from the depths, as XeGTAO makes it. The pass that
  writes the `EnvironmentVisibility` image reads the four texels around its pixel and weighs each by how near its
  depth is to the pixel's, as Filament upsamples its ambient occlusion. A pixel with no texel of its own surface,
  such as glass, a transparency layer or a thin edge, marches for itself. A porous surface, a proxy and a point
  where the earlier writes of the image leave no sky light do not read the map, so the pass leaves their texels. The
  prepass marks the first two in the alpha of its normal target.

The thin sheet is Magic's own and has no source. A porous point keeps Far Cry 4's fade.

> **Note:** The map holds no walls. With the thin sheet, a point in a room sees the sky under the roof, through the
> walls. Put a volume with `SkyOcclusionEffect` in each roofed room to block it
> ([PostProcessing](../PostProcessing/README.md#point-effects)).

```mermaid
flowchart LR
    V[View from above] --> C[Culling]
    C --> D[Depth of the opaque and masked batches]
    D --> X[Heights, blurred along x]
    X --> Y[Blurred along y]
    Y --> H[Horizons of each texel]
    H --> F[Shading: the sky's light]
```

## Passes

- **Depth:** each opaque and masked batch draws both sides of its faces, with the depth clamped, into a D32 map of
  `Size` texels on a side. The view starts `Above` metres over the camera and ends `Depth` metres under its top.
- **Blur:** two compute passes in `DeferredStage.Lighting` turn the depth into world heights and blur them with the
  talk's 7x7 Gaussian (weights 1, 6, 15, 20, 15, 6, 1 over 64), along x and then along y, into R32 maps.
- **Horizons:** one compute pass after the blur marches from each texel of the solid heights before the blur, and keeps
  the 8 horizons in two RGBA16F maps.

The talk draws the map one time, offline. The gem draws it again only when one of these is true:

- The camera moved `RedrawDistance` metres or more from where the map was drawn.
- The world's instances were replaced, their count changed, or one of them moved within the map. An instance that
  moves outside the map, however often, draws nothing again.
- An instance moved in a frame in which the views step did not run, as the step does not know where it moved.
- `Size` or `Extent` changed.
- A flush came after the last draw of the map. A new world flushes.
- The last frame that drew the map left out one of its passes, because a shader was not built yet.

Between redraws, the map keeps its heights and its centre.

## Limits

- It sees only what covers a point from above. A closed room under a roof gets no light from the sky, through its
  windows and its door too. The light that comes in through them comes from the sun and the ambient floor, as no gem
  makes bounce light.
- What is under the map's edge, past `Extent` / 2 from the camera, sees the whole sky. As the map stays where it was
  drawn until the camera moves `RedrawDistance`, that edge can be `Extent` / 2 - `RedrawDistance` from the camera.
- A porous material, one whose shader declares `Porous = 1` as `Foliage` does, takes Far Cry 4's height fade
  (McAuley, "Rendering the World of Far Cry 4", GDC 2015, slide 29): its sky goes from hidden at the height of the
  solid surfaces under it to seen at the height of the top of what covers it. The gem draws a second map of the solid
  batches alone for that. The slide gives no curve, so the fade is linear, which is a reading of the slide. A porous
  point reads the heights at `NORMAL_OFFSET` along the world x and z of its normal. A surface that faces down also
  moves down by that offset (Holbert, "Normal Offset Shadows", GDC 2011).

## Settings

`SkyOcclusionSettings`, category `SkyOcclusion`: `Extent` (128 m) and `Size` (1024). `Renderer` keeps the constants
of the view from above: `Above` (100 m), `Depth` (400 m) and `RedrawDistance` (16 m).
`SkyOcclusion/Occlusion.slang` keeps the constants of the shading: `NORMAL_OFFSET` (1 m), `FALLOFF` (0.25 m),
`UNDER_BIAS` (0.06 m), `HORIZON_REACH` (16 m) and `HORIZON_STEPS` (12). Only a porous point uses `NORMAL_OFFSET` and
`FALLOFF`.
