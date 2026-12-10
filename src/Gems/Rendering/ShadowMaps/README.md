# ShadowMaps

The shadow maps, ported from Bevy v0.20.1. The gem draws the shadows of
the sun, of the point lights and of the spot lights each frame.

- **The sun:** cascaded shadow maps, as Bevy's `CascadeShadowConfig`. The cascades follow the view, and each next
  cascade blends over the last one in their overlap.
- **A point light:** a cube of six depth maps, one for each face.
- **A spot light:** one depth map, at the size of a cascade.
- **Filter:** Bevy's default filter, `ShadowFilteringMethod::Gaussian`: Castano '13 for the sun and the spot lights,
  and a Gaussian over 8 samples for the point lights.
- **Soft shadows:** PCSS for a light that has a size: the radius of a point or spot light, and the soft shadow size of
  the sun's light row. The sun's is Godot's directional soft shadow: its penumbra grows with the distance from the
  caster to the receiver, by the angle of the sun's disc.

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

1. The views step makes `CasterViews`, in this order: the cascades of the sun, the six faces of each point light, then
   each spot light. Only lights that cast shadows get a view.
2. In `RenderStage.LightViewSetup`, after the whole prepass, the GPU fits the sun's cascades to that frame's depth
   (Sample Distribution Shadow Maps, as MJP's `SetupShadows.hlsl`): `DepthBounds.slang` finds the nearest and farthest
   depth, and `SetupCascades.slang` writes each cascade's row and its map's view row. Then each cascade's box shrinks to
   the light-space bounds of the samples that it holds (the tight partition bounds of SDSM). Both passes that read
   the depth for the fit read each second pixel in each direction. A surface one pixel thin that no sample reads,
   such as a twig before a far slope, can then be outside the box of its cascade. The last cascade holds each
   surface past its near bound, so that the farthest surface in view is never past each cascade. Each near plane moves
   towards the sun by the sun's depth bias, its normal bias and one texel, so that a receiver that its biases move
   never gets in front of a caster that clamps to the near plane, and by `SunCasterReach`, so that a caster within
   that distance keeps its own depth for the soft shadow. Each far plane moves away from the sun by its normal
   bias and one texel, so that each receiver's depth stays above 0. The culling, the maps and the shading read them in
   the same frame, so a sudden move of the camera finds every surface in a cascade. These are the only cascades: the
   CPU makes none, so until these passes are built the sun casts no shadow.
3. The culling gem keeps the casters that each shadow view sees, in draw list 2 and after, in the same stage.
4. The draw step draws each batch that casts shadows into the map of each view, in `RenderStage.LightViews`. It uses
   the material's `DrawDepthPixel`, so a masked material cuts out its shadow. A blended material and a material that light goes through cast no shadow,
   unless the material asset sets `castsShadows`.
5. The surfaces step, in `RenderStage.Lighting`, writes the shadows at each surface of the view and of each
   transparency layer into Core's surface images: the sun's cascades and the contact shadows into
   `DirectionalVisibility`, and the maps of the point and spot lights into `LocalLightVisibility`
   (`SurfaceShadows.slang`). The shading reads only the images, so it lights a surface as unshadowed when this gem is
   not in the project.

Each light in `LocalLightVisibility` takes the channel that `Shading/LightVisibility.slang` gives it: the shadowed
lights whose range holds the surface, in the order of the scene's lights, points first. A surface lit by more than
four of them takes no shadow of the fifth and later ones. The pass fetches no shadow where the light gives no light:
behind the surface's horizon, out of its range or out of a spot light's cone.

The debug view `ShadowMaps.Cascades` draws the hue of the cascade over the base colour of each opaque surface. A
transparency layer shows its base colour.

Each shadow view has a depth texture of its own (`D32Sfloat`), not a tile of an atlas. The GPU provider sets the
viewport to the whole target, and an indirect draw has no scissor. A tile would need a clip in the vertex stage and a
clamp in each sample. The shading finds each texture by its heap id.

## Contact shadows

Between a renderer's prepass and its light, the surfaces step's first compute pass marches a short ray from each pixel through the prepass
depth towards the view's directional light, the sun or the moon, and writes the part of the light that passes into a
mask: Bevy's contact shadows. The surfaces' pass multiplies the light's shadow by it. They catch the shadows where
two surfaces meet that the shadow map is too coarse to hold, such as the seam of a roof and a wall.
The constants `ContactShadowSteps` (8), `ContactShadowLength` (0.3 m) and `ContactShadowThickness` (0.1 m) of `SurfaceShadows`
are Bevy's `linear_steps`, `length` and `thickness`. The debug view `ShadowMaps.SunVisibility` shows the shadow with the mask.
The mask has half the view's size: the pass marches from each second pixel, and writes the depth of that pixel
beside the light. The surfaces' pass brings the light to its pixel with the depth weights of Filament's
`evaluateSSAO` (`HalfSize.slang`), so that a shadow does not cross an edge. The pass costs about 0.07 ms at
1920 x 1080 in Optimize, where the full size cost 0.24 ms. A seam whose occluder lies along the light, so that the
camera sees it edge on, keeps a little of the leak: the march finds no depth in front of it.
A surface that the prepass does not draw, such as glass, takes no contact shadow: the mask at its pixel is that of
the surface behind it.

## Settings

The category is `ShadowMaps`. The defaults are Bevy's, but the sizes of the maps. Bevy's `DirectionalShadowMapSize`
is 2048, and 1024 draws the cascades in half the time with the same picture. Bevy's `PointShadowMapSize` is 1024:
the 16 taps of a soft shadow read a map of 512 faster, which takes 0.3 ms from the lighting of a room with 2
lights at 1920 x 1080, and the penumbra filter hides the larger texels.

`Renderer` keeps the rest as constants: 4 cascades, the first from 0.1 m to 10 m, maps of 512 texels from the third
cascade on, a caster reach of 20 m towards the sun, and Unreal Engine's radius threshold of 0.01.

| Setting | Default | What it sets |
| --- | --- | --- |
| `DirectionalShadowMapSize` | 1024 | Texels along an edge of a cascade and of a spot light's map |
| `PointShadowMapSize` | 512 | Texels along an edge of a face of a point light's cube |
| `MaximumDistance` | 1000 | Metres to the far bound of the last cascade |
| `MaxPointLightShadowMaps` | 4 | The point lights that get a cube, in the order of the scene's lights |
| `MaxSpotLightShadowMaps` | 8 | The spot lights that get a map, in the order of the scene's lights |

The map of a point or spot light is kept from frame to frame. It is drawn again only when one of these changes:

- The light's place, direction, range or angle, or the size of its map.
- The scene's instances, or an instance that moved within the light's range.
- The world, or whether there are proxies to draw.
- The map was not asked for in the frame before, or a shader of one of its passes was not built yet.

A kept map holds each caster in the light's range at its finest level of detail, and the culling gives it no
receiver mask: it outlasts the camera's place. So its shadows are those of the meshes themselves.
Measured in Optimize at 1920 x 1080 with 4 point lights, a kept frame has 94 passes in place of 142 and takes about
0.9 ms less GPU time.

A light beyond the counts casts no shadow. The overlap of the cascades is Bevy's 0.2, which the shading also
holds.

## Limits

- Magic has no cube textures, no texture arrays and no comparison samplers. The shading compares each texel with a
  2x2 gather and the bilinear weights. At the edge of a cube face, the gather clamps, where a hardware cube filter
  reads into the next face.
- What is nearer to the sun than a cascade's near plane clamps to it through the pipeline's depth clamp, as Bevy's
  `unclipped_depth`. Its penumbra is that of a caster on the near plane, which is narrower than its own. Bevy also writes the depth that it did not clamp in the pixel stage. This gem does not, as
  `DrawDepthPixel` writes no depth.
- The maps are drawn again for each view, as the culling keeps the casters of each view's shadow views.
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
