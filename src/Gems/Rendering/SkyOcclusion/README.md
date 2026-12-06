# SkyOcclusion

The SkyOcclusion gem dims the sky's light under what covers a point, such as a roof or a canopy. It is the World
Ambient Occlusion of Assassin's Creed (Wronski, "Assassin's Creed 4: Black Flag: Lighting, Weather and Atmospheric
Effects", Ubisoft, 2014, slides 41 to 43). The talk gives no code, so the gem is written from it.

## How it plugs in

`Renderer` has two steps. Each runs one time for each view.

- `IRender<SkyOcclusionViewInputs, SkyOcclusionViews>` takes the `ForwardView`. It returns one orthographic view from
  above, centred on the camera at whole texels. The GPU culling gem culls the opaque and masked instances for it,
  after the views of the shadows. When the map keeps what it drew, the step
  returns no view, and the culling and the draws of the map do not run.
- `IRender<SkyOcclusionInputs, SkyOcclusion>` draws the depth of that view, turns it into heights, blurs them, and
  returns the `SkyOcclusion` record of ForwardRendering.
- This gem fills `ForwardRendering/SkyOcclusion.slang`. `get_sky_occlusion` reads the blurred height over a point, at an
  offset along the world x and z of its normal, and fades the sky from 1 at that height to 0 at `Falloff` under it. A surface that
  faces down also moves down by the same offset along its normal (Holbert, "Normal Offset Shadows", GDC 2011), so a
  ceiling under a ridge does not read the lower far slope.

A solid point under a cover sees no sky, however thin the cover is. The pass along x also keeps the heights before
the blur. `get_sky_occlusion` reads the lowest of the 4 texels of those heights around its sample. When that is more
than 2 x `UnderBias` over the point, the point is under a cover and its sky is 0. Without this test, a point within
`Falloff` under the top of a roof thinner than `Falloff` saw part of the sky, as did the walls at a roof's seams.
The talk does not give this test.

The forward shading multiplies the sky's diffuse and specular light by it, and not the light that bounces, as the talk
applies it to the sky's ambient light only.

## The part of the sky that a point sees

With `SkyOcclusion.IsHorizonOn`, the default, a solid point does not take the fade above. It takes the part of its
sky that it sees, from 0 to 1:

- A march over the heights before the blur goes along 8 fixed directions, out to `HorizonReach`. In each direction,
  the highest surface gives the horizon. This is the sky-view factor of xarray-spatial.
- For a point in the open, the gem bakes the horizons of each texel at the texel's own height when it draws the
  heights (`BakeHorizons.slang`), into two RGBA16F maps. The shading reads them, so such a pixel does not march.
  Measured at the cabin outside in Optimize, the march for each pixel cost 6.8 ms of GPU time a frame, and the baked
  horizons cost 1.4 ms.
- XeGTAO's slice integral weights the sky over each horizon by the normal of the surface. The sum is divided by the
  same sum with no horizon, so a wall with open ground before it sees all of its sky.
- A point under a cover, by the cover test above, takes the cover as a thin sheet and marches for itself, to find
  the edge of the sheet. It sees the sky between the far horizon and the edge of the sheet. So the ground under an eave, and the wall below it, see the sky past the eave.
- A cover that does not end within `HorizonReach` hides the sky.
- A surface that faces up and slopes, such as a roof or a hill, is not a cover of its own points: the cover test
  holds each texel against the height of the surface's plane at the texel. Such a point reads the baked horizons
  and does not march.
- A direction that the surface faces away from gives no sky, so it does not march. For a wall, that is 3 to 5 of
  the 8 directions.
- The slice integral takes the cosines and the sines of its angles from the normal and the tangents with algebra.
  Measured in Optimize at 1920 x 1080, these three changes take 1.4 ms from the forward pass at the cabin outside
  (9.5 to 8.2 ms), 0.7 ms among the trees and 0.3 ms in the room. The march of the wall under the eaves is what is
  left: about 0.3 ms for each step of `HorizonSteps`.
- The directions are fixed, so the result has no noise and needs no history.
- The march runs at half the size of the view, in a compute pass after the prepass (`ScreenVisibility.slang`): one
  texel for each 2 by 2 pixels, with the normal of the surface made from the depths, as XeGTAO makes it. The forward
  shading reads the four texels around its pixel and weighs each by how near its depth is to the pixel's, as
  Filament upsamples its ambient occlusion. A pixel with no texel of its own surface, such as glass or a thin edge,
  marches for itself as before. A porous surface, an impostor and a point where the sky volumes leave no sky light
  do not read the map, so the pass leaves their texels. The prepass marks the first two in the alpha of its
  properties target. Measured in Optimize at 1920 x 1080 at the cabin outside, the forward pass falls from 8.0 to
  4.1 ms and the new pass takes 0.5 ms.

The thin sheet is Magic's own and has no source. A porous point keeps Far Cry 4's fade.

> **Note:** The map holds no walls. With the thin sheet, a point in a room sees the sky under the roof, through the
> walls. Put a volume with `SkyOcclusionEffect` in each roofed room to block it
> ([ForwardRendering](../ForwardRendering/README.md#point-effects)).

```mermaid
flowchart LR
    V[View from above] --> C[Culling]
    C --> D[Depth of the opaque and masked batches]
    D --> X[Heights, blurred along x]
    X --> Y[Blurred along y]
    Y --> H[Horizons of each texel]
    H --> F[Forward shading: the sky's light]
```

## Passes

- **Depth:** each opaque and masked batch draws both sides of its faces, with the depth clamped, into a D32 map of
  `Size` texels on a side. The view starts `Above` metres over the camera and ends `Depth` metres under its top.
- **Blur:** two compute passes in `ForwardStages.Lighting` turn the depth into world heights and blur them with the
  talk's 7x7 Gaussian (weights 1, 6, 15, 20, 15, 6, 1 over 64), along x and then along y, into R32 maps.
- **Horizons:** one compute pass after the blur marches from each texel of the heights before the blur, and keeps
  the 8 horizons in two RGBA16F maps.

The talk draws the map one time, offline. The gem draws it again only when one of these is true:

- The camera moved `RedrawDistance` metres or more from where the map was drawn.
- The scene's instances were replaced, their count changed, or one of them moved within the map. An instance that
  moves outside the map, however often, draws nothing again.
- `Size`, `Extent`, `Above`, `Depth`, `IsHorizonOn`, `HorizonReach` or `HorizonSteps` changed.
- The map was not drawn or kept in the frame before.

Between redraws, the map keeps its heights and its centre.

## Limits

- A height map cannot tell a sloped roof beside a point from open sky beside it. A face under the apex of a roof,
  such as the side of a ridge beam, reads the roof down the slope at its offset. That roof is lower than the face, so
  the face sees the sky.

- It sees only what covers a point from above. A closed room under a roof gets no light from the sky, through its
  windows and its door too. The light that comes in through them comes from the sun and the ambient floor, as no gem
  makes bounce light.
- What is under the map's edge, past `Extent` / 2 from the camera, sees the whole sky.
- A porous material, one whose shader declares `Porous = 1` as `Foliage` does, takes Far Cry 4's height fade
  (McAuley, "Rendering the World of Far Cry 4", GDC 2015, slide 29): its sky goes from hidden at the height of the
  solid surfaces under it to seen at the height of the top of what covers it. The gem draws a second map of the solid
  batches alone for that. The slide gives no curve, so the fade is linear, which is a reading of the slide. A solid
  material keeps the talk's occlusion, so a ceiling under a roof gets no sky through the roof. As the map stays where it was
  drawn until the camera moves `RedrawDistance`, that edge can be `Extent` / 2 - `RedrawDistance` from the camera.

## Settings

`SkyOcclusionSettings`, category `SkyOcclusion`: `Extent` (128 m), `Size` (1024), `Above` (100 m), `Depth` (400 m),
`NormalOffset` (1 m), `Falloff` (0.25 m), `UnderBias` (0.06 m), `RedrawDistance` (16 m), `IsHorizonOn` (`true`),
`HorizonReach` (16 m) and `HorizonSteps` (12). With `IsHorizonOn`, a solid point does not use `NormalOffset` and
`Falloff`.
