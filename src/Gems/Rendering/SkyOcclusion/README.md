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

```mermaid
flowchart LR
    V[View from above] --> C[Culling]
    C --> D[Depth of the opaque and masked batches]
    D --> X[Heights, blurred along x]
    X --> Y[Blurred along y]
    Y --> F[Forward shading: the sky's light]
```

## Passes

- **Depth:** each opaque and masked batch draws both sides of its faces, with the depth clamped, into a D32 map of
  `Size` texels on a side. The view starts `Above` metres over the camera and ends `Depth` metres under its top.
- **Blur:** two compute passes in `ForwardStages.Lighting` turn the depth into world heights and blur them with the
  talk's 7x7 Gaussian (weights 1, 6, 15, 20, 15, 6, 1 over 64), along x and then along y, into R32 maps.

The talk draws the map one time, offline. The gem draws it again only when one of these is true:

- The camera moved `RedrawDistance` metres or more from where the map was drawn.
- The scene's instances were replaced, their count changed, or one of them moved.
- `Size`, `Extent`, `Above` or `Depth` changed.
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
`NormalOffset` (1 m), `Falloff` (0.25 m), `UnderBias` (0.06 m) and `RedrawDistance` (16 m).
