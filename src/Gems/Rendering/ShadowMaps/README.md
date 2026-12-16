# ShadowMaps

The shadow maps, ported from Bevy v0.20.1. The gem draws the shadows of
the sun, of the point lights, of the spot lights and of the rect lights each frame.

- **The sun:** cascaded shadow maps, as Bevy's `CascadeShadowConfig`. The cascades follow the view, and each next
  cascade blends over the last one in their overlap.
- **A point light:** a cube of six depth maps, one for each face.
- **A spot light:** one depth map, at the size of a cascade.
- **A capture view** (`RenderView.CaptureOf`): one cascade of the sun of its own, with a smaller map and no far
  caster maps. It shares the maps of the lights of its camera's view when that view drew them in the frame. Else its
  lights are unshadowed.
- **A rect light:** the cube of a point light at the centre of the rectangle. Bevy's rect light has no shadow, so
  this shadow is Magic's own and not a port.
- **Filter:** Bevy's default filter, `ShadowFilteringMethod::Gaussian`: Castano '13 for the sun and the spot lights,
  and a Gaussian over 8 samples for the point lights.
- **Soft shadows:** PCSS for a light that has a size: the radius of a point or spot light, the radius of a disc with
  the area of a rect light's rectangle, and the soft shadow size of the sun's light row. The sun's is Godot's
  directional soft shadow: its penumbra grows with the distance from the caster to the receiver, by the angle of the
  sun's disc. Each of the sun's first two cascades has a second map for the casters far towards the sun
  ([The far caster maps](#the-far-caster-maps)).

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

1. The views step makes `CasterViews`, in this order: the cascades of the sun, the far caster maps of its first two
   cascades, the six faces of each point light, each spot light, then the six faces of each rect light. Only lights
   that cast shadows get a view. A point, spot or rect light gets its views only in a frame that draws its map again.
2. In `CullStage.LightViewSetup`, after the whole prepass, the GPU fits the sun's cascades to that frame's depth
   (Sample Distribution Shadow Maps, as MJP's `SetupShadows.hlsl`): `DepthBounds.slang` finds the nearest and farthest
   depth, and `SetupCascades.slang` writes each cascade's row and its map's view row. Then each cascade's box shrinks to
   the light-space bounds of the samples that it holds (the tight partition bounds of SDSM). Both passes that read
   the depth for the fit read each second pixel in each direction. A surface one pixel thin that no sample reads,
   such as a twig before a far slope, can then be outside the box of its cascade. The last cascade holds each
   surface past its near bound, so that the farthest surface in view is never past each cascade. Each near plane moves
   towards the sun by the sun's depth bias, its normal bias and one texel, so that a receiver that its biases move
   never gets in front of a caster that clamps to the near plane, and by `SunCasterReach`, so that a caster within
   that distance keeps its own depth for the soft shadow. Each far plane moves away from the sun by its normal
   bias and one texel, so that each receiver's depth stays above 0. The same pass writes the view of each far caster
   map. The culling, the maps and the surfaces step read them in the same frame, so a sudden move of the camera
   finds every surface in a cascade. These are the only
   cascades: the CPU makes none, so until these passes are built the sun casts no shadow.
3. The culling gem keeps the casters that each shadow view sees, in draw list 2 and after, in the same stage.
4. The draw step draws each batch that casts shadows into the map of each view, in `CullStage.LightViews`. It uses
   the renderer's `DepthShaders`: `DrawDepthPixel`, and `DrawMaskedDepthPixel` for a masked batch, so a masked material
   cuts out its shadow.
   A blended material and a material that light goes through cast no shadow, unless the material asset sets
   `castsShadows`.
5. The surfaces step, in `DeferredStage.Lighting`, writes the shadows at each surface of the view and of each
   transparency layer into the renderer's surface images: the sun's cascades and the contact shadows into
   `DirectionalVisibility`, and the maps of the point, spot and rect lights into `LocalLightVisibility`
   (`SurfaceShadows.slang`). The shading reads only the images, so it lights a surface as unshadowed when this gem is
   not in the project.

Each light in `LocalLightVisibility` takes the channel that `DeferredRendering/LightVisibility.slang` gives it: the shadowed
lights whose range holds the surface, in the order of the world's lights, which is the point lights, the spot lights,
then the rect lights. A surface lit by more than four of them takes no shadow of the fifth and later ones. The pass
fetches no shadow where the light gives no light: behind the surface's horizon, out of its range, out of a spot
light's cone or behind a rect light's rectangle.

The debug view `ShadowMaps.Cascades` draws the hue of the cascade over the base colour of each opaque surface. A
transparency layer shows its base colour.

Each shadow view has a depth texture of its own (`D32Sfloat`), not a tile of an atlas. The GPU provider sets the
viewport to the whole target, and an indirect draw has no scissor. A tile would need a clip in the vertex stage and a
clamp in each sample. The surfaces step finds each texture by its heap id.

## The far caster maps

Godot's filter takes one mean distance of the blockers around a receiver, and the width of the penumbra from it. A
tree 30 m towards the sun and a window frame 3 m from the floor were both blockers of the sun patch in the cabin. The
frame's edge then took the wide penumbra of the tree, and the patch had no straight edge. A map keeps only the first
surface from the light, so one map cannot give both blockers.

So each of the sun's first two cascades has two maps over the same square:

```mermaid
flowchart LR
    A[Casters within 20 m towards the sun] --> B[The cascade's map]
    C[Casters farther towards the sun] --> D[The far caster map]
    B --> E[Godot's filter, the blockers before the receiver]
    D --> F[Godot's filter, the blockers before the split plane]
    E --> G[The product]
    F --> G
```

- **The cascade's map** clips at its near plane, `SunCasterReach` (20 m) towards the sun from its receivers. It has
  no depth clamp, so a caster before that plane is not in it.
- **The far caster map** has half the texels of `DirectionalShadowMapSize` along an edge, which is a quarter of the
  first cascade's and half of the second's. Its near plane is `SunFarCasterReach` (120 m) towards the sun, and it
  clamps what is before that plane. Its row holds the depth of the split plane: the cascade's near plane,
  and 1 m past it. A texel is a blocker when its depth is above that depth. The culling keeps only the casters with a
  part before the split plane for it.
- **The overlap of 1 m** is there because the texels of the far caster map are the larger. With no overlap, a
  surface that crosses the split plane has texels that are in neither map, and the sun lights a line through it. A
  caster in the overlap is in both maps, and its penumbra is then a little darker than its true one.
- **The product** of the two filters is the part of the sun that a receiver sees, as for two blockers that do not
  depend on each other. Where the first filter finds no light, the pass does not run the second.

The third and the fourth cascade keep one map with a depth clamp: their texels are larger than the soft edge of a near
caster. In their blend with the second cascade, the picture goes from the two filters to the one.

The technique is Magic's own, with no source. Measured in Optimize at 1920 x 1080 at hour 12, as the mean of two runs,
it adds 0.14 ms of GPU time in the cabin's room, 0.38 ms outside at the door and 0.27 ms among the trees. Most of it is
the second filter in the surfaces' pass, and the culling of the two more views.

## Contact shadows

Between a renderer's prepass and its light, the surfaces step's first compute pass marches a short ray from each
pixel through the prepass depth towards the view's directional light, the sun or the moon, and writes the part of the
light that passes into a mask: Bevy's contact shadows. The surfaces' pass multiplies the light's shadow by it. They
catch the shadows where two surfaces meet that the shadow map is too coarse to hold, such as the seam of a roof and a
wall. The constants `LINEAR_STEPS` (8), `LENGTH` (0.3 m) and `THICKNESS` (0.1 m) of `ContactShadows.slang` are
Bevy's `linear_steps`, `length` and `thickness`. The debug view `ShadowMaps.SunVisibility` shows the shadow with the
mask.
The mask has half the view's size: the pass marches from each second pixel, and writes the depth of that pixel
beside the light. The surfaces' pass brings the light to its pixel with the depth weights of Filament's
`evaluateSSAO` (`HalfSize.slang`), so that a shadow does not cross an edge. The pass costs about 0.07 ms at
1920 x 1080 in Optimize, where the full size cost 0.24 ms. A seam whose occluder lies along the light, so that the
camera sees it edge on, keeps a little of the leak: the march finds no depth in front of it.
A surface that the prepass does not draw, such as glass, takes no contact shadow: the mask at its pixel is that of
the surface behind it.

## Settings

The category is `ShadowMaps`. The defaults are Bevy's, but the sizes of the maps and `MaximumDistance`. Bevy's
`DirectionalLightShadowMap` is 2048, and 1024 draws the cascades in half the time. Only the first cascade shows the
difference, so it alone has 2048. Bevy's `PointLightShadowMap` is 1024: the 16 taps of a soft shadow read a map of
512 faster, which takes 0.3 ms from the lighting of a room with 2 lights at 1920 x 1080, and the penumbra filter
hides the larger texels.

`Renderer` keeps the rest as constants: 4 cascades, the first from 0.1 m to 10 m, two times the texels along an edge
for the first cascade, maps of 512 texels from the third cascade on, a caster reach of 20 m towards the sun, a far
caster map for each of the first two cascades with half the setting's texels along an edge and a reach of 120 m, and
Unreal Engine's radius threshold of 0.01.

The first cascade has 2048 texels along an edge because it holds the surfaces nearest the camera. There a texel of
1024 covered about 6 pixels of a view 2560 pixels wide, and the edge of a sun patch on a floor showed the texels as a
comb of steps, the fault
"Texel steps on the edge of a sun patch" in [the faults](../../../../docs/skills/rendering/FAULTS.md).
Measured in Optimize at 1920 x 1080 at hour 12, as the mean of two runs, the larger map adds 0.17 ms of GPU time in
the cabin's room, 0.12 ms outside at the door and 0.55 ms among the trees. Most of it is the depth draw of the
foliage into the map.

| Setting | Default | What it sets |
| --- | --- | --- |
| `DirectionalShadowMapSize` | 1024 | Texels along an edge of a cascade (the first: 2 times as many) and of a spot light's map |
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
- What is nearer to the sun than the near plane of a far caster map, or of the third or the fourth cascade, clamps
  to it through the pipeline's depth clamp, as Bevy's `unclipped_depth`. Its penumbra is that of a caster on the near
  plane, which is narrower than its own. Bevy also writes the depth that it did not clamp in the pixel stage. This
  gem does not, as `DrawDepthPixel` writes no depth.
- A caster within 20 m towards the sun and one nearer to the receiver still share one mean distance, in the
  cascade's map. A bush 10 m from a window blurs the frame's edge more than the frame's own distance does.
- The maps are drawn again for each view, as the culling keeps the casters of each view's shadow views.
- A rect light casts its shadow from the centre of its rectangle, and the shadow is as soft in each direction as that
  of a disc with the area of the rectangle. The light of the whole rectangle gives a shadow that is softer along the
  long side of the rectangle. A caster that hides the centre and not all of the rectangle gives a full shadow here.
- The cube of a rect light has all six faces, also those behind the rectangle, where the light gives no light. The
  samples of the soft shadow of a surface near the plane of the rectangle read those faces.
- A wall that stands on a floor does not stop all the light of a large rect light. The filter of the soft shadow is
  as wide as the penumbra of the disc, and its samples that point lower than the receiver read the lit floor in front
  of the wall. In the booth of the Volumes domain, 6 % of the light of the 4 m by 1.5 m panel reaches the ground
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
