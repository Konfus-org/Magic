# ShadowMaps

The shadow maps, ported from Bevy v0.20.1. The gem draws the shadows of
the sun, of the point lights, of the spot lights and of the rect lights each frame.

- **The sun:** cascaded shadow maps, as Bevy's `CascadeShadowConfig`. The cascades follow the view, and each next
  cascade blends over the last one in their overlap. In the overlap, each pixel reads one cascade, which a dither
  picks, and the temporal anti-aliasing takes the mean.
- **A point light:** a cube of six depth maps, one for each face.
- **A spot light:** one depth map, at the size of a cascade.
- **A capture view** (`RenderView.CaptureOf`): one cascade of the sun of its own, fitted to its own depth, as the
  camera's cascades are fitted to the camera's depth. The camera's cascades hold only the surfaces that the camera
  sees. Its map has `DirectionalShadowMapSize` texels along an edge, and it keeps no map across frames. It shares the
  maps of the lights of its camera's view when that view drew them in the frame. Else its lights are unshadowed.
- **A rect light:** the cube of a point light at the centre of the rectangle. Bevy's rect light has no shadow, so
  this shadow is Magic's own and not a port.
- **Filter:** Bevy's default filter, `ShadowFilteringMethod::Gaussian`: Castano '13 for the sun and the spot lights,
  and a Gaussian over 8 samples for the point lights.
- **Soft shadows:** PCSS for a point, spot or rect light that has a size: the radius of a point or spot light, and the
  radius of a disc with the area of a rect light's rectangle. The sun has no PCSS: its penumbra is that of Castano '13,
  which does not grow with the distance from the caster. In Optimize at 1920 x 1080, the sun's PCSS took 0.2 to 0.35 ms
  in the surfaces' pass, against Castano '13.
- **Screen-space shadow of the sun:** Bend Studio's screen-space shadows, from Days Gone
  (`ScreenSpaceShadows.cs`). Rays of the view march towards the sun through the prepass depth. They find the shadows
  that are smaller than a texel of the cascades, such as the shade under each row of needles of a far tree. The
  surfaces' pass multiplies it into the sun's shadow at the opaque surfaces. In Optimize at 1920 x 1080 it takes about
  0.1 to 0.2 ms. `ShadowMapsSettings.ScreenSpaceShadows` turns it off.
- **Kept maps of the sun:** the camera's view keeps the maps of its third and fourth cascades across frames, and draws
  each of them again in each fourth frame ([The kept maps of the sun](#the-kept-maps-of-the-sun)).

## How it plugs in

The renderer has three render steps for each view.

```mermaid
flowchart LR
    A[ShadowInputs] --> B[Views step]
    B --> C[CasterViews]
    C --> D[Culling gem]
    D --> E[DrawLists]
    E --> F[Draw step]
    F --> G[DrawnShadowMaps]
    G --> H[Surfaces step]
    H --> I[DirectionalVisibility and LocalLightVisibility]
    I --> J[The renderer's light]
```

1. The views step makes `CasterViews`, in this order: the cascades of the sun, the six faces of each point light, each
   spot light, then the six faces of each rect light. Only lights that cast shadows get a view. A point, spot or rect
   light gets its views only in a frame that draws its map again.
2. In `CullStage.LightViewSetup`, after the whole prepass, `SetupCascades.slang` writes each cascade's row and its
   map's view row. The cascades split the static bounds of Bevy's `calculate_cascade_bounds`: the first ends at 10 m
   and the last at `ShadowMapsSettings.MaximumDistance`. They do not follow the nearest and farthest depth of the
   frame, as the cascades of Sample Distribution Shadow Maps (SDSM) do: with the jitter of the temporal
   anti-aliasing, a far surface that shows between leaves in some frames moved each split, and the shadow edges
   flickered. Then each cascade's box shrinks to the light-space bounds of the samples that it holds (the tight
   partition bounds of SDSM, as MJP's `SetupShadows.hlsl`). That pass reads each second pixel in each direction. A
   surface one pixel thin that no sample reads, such as a twig before a far slope, can then be outside the box of its
   cascade. Each near plane moves
   towards the sun by the sun's depth bias, its normal bias and one texel, so that a receiver that its biases move
   never gets in front of a caster that clamps to the near plane. Each far plane moves away from the sun by its normal
   bias and one texel, so that each receiver's depth stays above 0. Then a last pass writes the rows of the kept maps
   ([The kept maps of the sun](#the-kept-maps-of-the-sun)). The culling, the maps and the surfaces step read them in the
   same frame, so a sudden move of the camera finds every surface in a cascade. These are the only cascades: the CPU
   makes none, so until these passes are built the sun casts no shadow.
3. The culling gem keeps the casters that each shadow view sees, in draw list 2 and after, in the same stage.
4. The draw step draws each batch that casts shadows into the map of each view, in `CullStage.LightViews`. It uses
   the renderer's `DepthShaders`: `DrawDepthPixel`, and `DrawMaskedDepthPixel` for a masked batch, so a masked material
   cuts out its shadow.
   A blended material and a material that light goes through cast no shadow, unless the material asset sets
   `castsShadows`.
5. The surfaces step, in `DeferredStage.Lighting`, writes the shadows at each surface of the view and of each
   transparency layer into the renderer's surface images: the sun's cascades into `DirectionalVisibility`, and the maps
   of the point, spot and rect lights into `LocalLightVisibility` (`SurfaceShadows.slang`). The shading reads only the
   images, so it lights a surface as unshadowed when this gem is not in the project.

Each light in `LocalLightVisibility` takes the channel that `DeferredRendering/LightVisibility.slang` gives it: the
shadowed lights whose range holds the surface, in the order of the world's lights, which is the point lights, the spot
lights, then the rect lights. A surface lit by more than four of them takes no shadow of the fifth and later ones. The
pass fetches no shadow where the light gives no light: behind the surface's horizon, out of its range, out of a spot
light's cone or behind a rect light's rectangle.

The debug view `ShadowMaps.Cascades` draws the hue of the cascade over the base colour of each opaque surface. A
transparency layer shows its base colour.

Each shadow view has a depth texture of its own (`D32Sfloat`), not a tile of an atlas. The GPU provider sets the
viewport to the whole target, and an indirect draw has no scissor. A tile would need a clip in the vertex stage and a
clamp in each sample. The surfaces step finds each texture by its heap id.

## The kept maps of the sun

The camera's view keeps two maps of the sun across frames: the maps of the third and the fourth cascade. The first two
cascades follow the camera in each frame, as the shadows near the camera need. The pass `KeepSunMaps` of
`SetupCascades.slang` runs after the fit of the frame. It draws a kept map again in one of these cases:

- It is the map's turn. Each map gets its turn each fourth frame, and the two maps take their turns in two
  following frames.
- The map's fit does not hold the fit of this frame: its square, or its depth along the light.
- The map's texels are more than 1.25 times coarser than those of a kept map of this frame's fit.
- The sun turned by more than a texel of the map across its depth.
- The map lacks what it was drawn with: it is new, a flush came, a pass was left out, or the proxies came or went.

A kept map's fit is the fit of the frame that draws it, 1.25 times wider and as far again along the light. Its map has
1.25 times the texels along an edge, so its texels keep their size: 640 for a cascade.

In a frame that does not draw a kept map, the culling skips its view, and the map keeps its depth. A
draw with a count that the GPU writes clears the map only in a frame that draws it. The surfaces step reads each kept
map with the matrix that drew it, and finds the cascade of a surface by the bounds of this frame.

The culling gives a kept map no receiver mask, as a kept map outlasts the camera's place. So the map holds each caster
in its frustum, and a surface that comes into view finds its casters in the map.

Moved casters are not in the key of a kept map. So the far shadow of a thing that moves follows it up to four frames
late.

## Settings

The category is `ShadowMaps`. The defaults are Bevy's, but the sizes of the maps and `MaximumDistance`. Bevy's
`DirectionalLightShadowMap` is 2048, and 768 draws the cascades in about a third of the time. Only the first cascade
shows the difference, so it alone has two times as many texels, 1536. In Optimize at 1920 x 1080 at hour 12, 768 takes
0.13 ms of GPU time from the cabin's room, 0.33 ms outside at the door and 0.54 ms among the trees, against 1024. At
512, the edge of the sun patch inside the door showed the texels as steps again. Bevy's `PointLightShadowMap` is 1024:
the 16 taps of a soft shadow read a map of 512 faster, which takes 0.3 ms from the lighting of a room with 2 lights at
1920 x 1080, and the penumbra filter hides the larger texels.

`Renderer` keeps the rest as constants: 4 cascades, the first from 0.1 m to 10 m, two times the texels along an edge
for the first cascade, maps of 512 texels from the third cascade on, kept maps 1.25 times wider than their fit, and
Unreal Engine's radius threshold of 0.01.

The first cascade has two times the texels along an edge because it holds the surfaces nearest the camera. There a texel
of 1024 covered about 6 pixels of a view 2560 pixels wide, and the edge of a sun patch on a floor showed the texels as a
comb of steps, the fault "Texel steps on the edge of a sun patch" in [the
faults](../../../../docs/skills/rendering/FAULTS.md). Measured in Optimize at 1920 x 1080 at hour 12, as the mean of two
runs, the larger map adds 0.17 ms of GPU time in the cabin's room, 0.12 ms outside at the door and 0.55 ms among the
trees. Most of it is the depth draw of the foliage into the map.

| Setting | Default | What it sets |
| --- | --- | --- |
| `DirectionalShadowMapSize` | 768 | Texels along an edge of a cascade (the first: 2 times as many) and of a spot light's map |
| `PointShadowMapSize` | 512 | Texels along an edge of a face of a point light's cube |
| `MaximumDistance` | 1000 | Metres to the far bound of the last cascade |
| `MaxPointLightShadowMaps` | 4 | The point and rect lights that get a cube, in the order of the world's lights |
| `MaxSpotLightShadowMaps` | 8 | The spot lights that get a map, in the order of the world's lights |

The map of a point, spot or rect light is kept from frame to frame. It is drawn again only when one of these is true:

- The light's place, direction, range or angle, or the size of its map changed.
- The world's instances changed, or an instance moved within the light's range.
- An instance moved in a frame in which the views step did not run, as the step does not know where it moved.
- The proxies to draw came or went.
- A flush came after the last draw of the map. A new world flushes.
- The last frame that drew the map left out one of its passes, because a shader was not built yet.

A map that no caster draws into is cleared one time, and shows no shadow. When nothing in the world casts a shadow,
no light gets a map.

A kept map holds each caster in the light's range at its finest level of detail, and the culling gives it no
receiver mask: it outlasts the camera's place. So its shadows are those of the meshes themselves.
Measured in Optimize at 1920 x 1080 with 4 point lights, a kept frame has 94 passes in place of 142 and takes about
0.9 ms less GPU time.

A light beyond the counts casts no shadow. The overlap of the cascades is Bevy's 0.2, which
`ShadowMaps/Shadows.slang` also holds.

## Limits

- Magic has no cube textures, no texture arrays and no comparison samplers. The surfaces step compares each texel with
  a 2x2 gather and the bilinear weights. At the edge of a cube face, the gather clamps, where a hardware cube filter
  reads into the next face.
- What is nearer to the sun than the near plane of a cascade clamps to it through the pipeline's depth clamp, as
  Bevy's `unclipped_depth`. Bevy also writes the depth that it did not clamp in the pixel stage. This
  gem does not, as `DrawDepthPixel` writes no depth.
- The sun's shadow has the same soft edge at each distance from its caster. A tree's shadow far from the tree is
  sharper than the sun's disc makes it.
- The maps are drawn again for each view, as the culling keeps the casters of each view's shadow views.
- A kept map of the sun shows a moved caster up to four frames late, and a sun that turns less than a texel across a
  map's depth up to four frames late.
- A rect light casts its shadow from the centre of its rectangle, and the shadow is as soft in each direction as that
  of a disc with the area of the rectangle. The light of the whole rectangle gives a shadow that is softer along the
  long side of the rectangle. A caster that hides the centre and not all of the rectangle gives a full shadow here.
- The cube of a rect light has all six faces, also those behind the rectangle, where the light gives no light. The
  samples of the soft shadow of a surface near the plane of the rectangle read those faces.
- A wall that stands on a floor does not stop all the light of a large rect light. The filter of the soft shadow is
  as wide as the penumbra of the disc, and its samples that point lower than the receiver read the lit floor in front
  of the wall. In the light lab of the Volumes domain, 6 % of the light of the 4 m by 1.5 m panel reaches the ground
  behind the side wall. A panel of 0.4 m by 0.15 m gives 0.6 %.
- The sun's cascades fit the depth of the opaque prepass. A surface that only the transparency draws, as glass that
  blends, gets no cascade where it lies outside the boxes of the opaque samples, and the sun lights it unshadowed.

## Shadow casters

A model that casts shadows obeys these rules, or light gets in where it must not:

- The model is closed where light must not pass: no hole and no gap at a seam between two parts. Test it with rays from
  the surfaces inside, both towards the sun and out from the camera's places: a gap that faces down, such as one over
  the top log of a wall under the eaves, lets no sun in but shows the sky's light on the outside surfaces behind it.
  The cabin's model closes that gap with a board on the top log of each long wall.
- A caster that must keep the sun off a surface just behind it is thicker than the sun's biases move that surface:
  the depth bias, 2 cm along the light, and the normal bias, 1.8 times the square root of 2 texels of the cascade
  along the surface's normal. A thinner board lets the sun through to a surface that touches its back.

## Sources

See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Each ported file names its source and its changes from the
source at its top.
