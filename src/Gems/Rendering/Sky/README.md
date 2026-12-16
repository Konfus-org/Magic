# Sky

The Sky gem draws the world's sky and gives the surfaces the light of the sky.

- The sky is a port of Godot's `ProceduralSkyMaterial` (Godot commit 7c97c297, MIT): a gradient from the top of the
  sky to the horizon, a gradient of the ground under the horizon, and the disc and halo of the sun or the moon.
- The light of the sky is a port of Bevy's `GeneratedEnvironmentMapLight` (Bevy v0.20.1). The gem filters the sky
  cube into a diffuse map and a specular map, and the shading samples them with Bevy's `environment_map_light`.

## What it draws

The gem has two render steps:

| Step | Runs | Takes | Makes |
| --- | --- | --- | --- |
| The sky cube and its filter | Once a frame | `GpuWorld` | `EnvironmentLight` |
| The sky behind a view | Once for each view | `SkyDrawInputs(RenderView, GpuWorld)` | Nothing |

- The sky cube is the sky in all directions, with no disc. The gem draws it and filters it again only when the sky
  or its light changes, after a flush, and after a frame that left out one of its passes. Between, the maps keep
  their light
  ([The filter](#the-filter)). The step makes the renderer's `EnvironmentLight` record, which a renderer's light step takes.
- The sky behind a view is a port of Bevy's skybox (Bevy v0.20.1). It is Core's full-screen triangle
  (`DrawShaders.CreateFullscreen`) with the skybox's pixel shader, in the stage `DeferredStage.Background`. It tests the prepass depth and draws only
  where the depth is 0, where no surface is. It evaluates the sky along each pixel's ray, with the disc, and
  multiplies it by the view's exposure.

`Renderer` has the two steps, the sky's material and the sky behind a view. `SkyLight` has the sky cube. It filters
the cube with the renderer's `EnvironmentFilter`.

## The material

The world's `Sky` component names a material. Its shader is `Sky/ProceduralSky`. The gem's own material,
`Materials/Sky.mat`, has Godot's defaults. A sky with no material uses it.

The params have the names of Godot's properties in camel case. A param that the material leaves out takes Godot's
default. The colours are linear: Godot's defaults are sRGB, and the material holds their linear values.

| Param | Kind | Default | What it does |
| --- | --- | --- | --- |
| `skyTopColor` | Colour | 0.1226, 0.17391, 0.26327 | The colour of the sky straight up. |
| `skyHorizonColor` | Colour | 0.37529, 0.3876, 0.40753 | The colour of the sky at the horizon. |
| `skyCurve` | Number | 0.15 | How fast the sky changes from the horizon colour to the top colour. |
| `skyEnergyMultiplier` | Number | 1 | What the sky's colours are multiplied by. |
| `groundBottomColor` | Colour | 0.0331, 0.02425, 0.01593 | The colour of the ground straight down. |
| `groundHorizonColor` | Colour | 0.37529, 0.3876, 0.40753 | The colour of the ground at the horizon. |
| `groundCurve` | Number | 0.02 | How fast the ground changes from the horizon colour to the bottom colour. |
| `groundEnergyMultiplier` | Number | 1 | What the ground's colours are multiplied by. |
| `sunAngleMax` | Number | 30 | The degrees from the sun at which its halo starts. |
| `sunCurve` | Number | 0.15 | How fast the halo fades. |
| `energyMultiplier` | Number | 1 | What all of the sky is multiplied by. |

The gem does not port Godot's sky cover texture and its debanding.

## The light

The sky is in nits, as the sun is about 120 000 lux and the camera's exposure is physical.

- A colour of 1 is Godot's background intensity in physical light units, 30 000 nits, times the `Sky` component's
  brightness.
- At night the sky darkens. The sky is multiplied by the luminance of the directional light that lights the world, over
  the luminance of the full sun, 120 000 lux. Godot's sky has no day and night of its own. With the moon at 0.3 lux,
  the sky is 0.0000025 times as bright as at noon. With no directional light, the sky is black.
- The world's sun keeps its full illuminance until it sets. So the sky keeps its light until the sun goes under the
  horizon. The sky is then black until the sun is 8 degrees under the horizon. After that, the moon lights the sky
  while the moon is above the horizon.
- The halo blends towards the light's colour, with a luminance of 1 in the units of the sky's colours.
- The disc of the sun or the moon has its light's colour and luminance: its illuminance over the solid angle of its
  disc. The disc's angle is the light's `AngularSize`. A directional light in the `Default` mode has no disc and no
  halo.
- The sky behind a view is clamped to 65 504, the most that a half float holds, after the exposure. The sky cube is
  clamped to the same value.

## The filter

When the sky changes, these passes run in Bevy's order, all in the stage `DeferredStage.Lighting`:

```mermaid
flowchart TD
    Cube[Sky cube: level 0] --> First[Downsample: levels 1 to 6]
    First --> Second[Downsample: levels 7 and more]
    Second --> Radiance[GGX filter: each level of the specular map]
    Second --> Irradiance[Irradiance: the diffuse map]
```

| Pass | Port of | What it does |
| --- | --- | --- |
| Sky cube | Godot's `sky()` | Draws the sky in all directions into level 0 of the environment, in the faces of a cube texture. Bevy copies a cube texture there (`copy.wesl`). |
| Downsample | `downsample.wesl` | Makes the environment's mip chain with FidelityFX's single-pass downsampler. |
| Specular filter | `generate_radiance_map` | Filters each level with the GGX distribution of its roughness: 0 at level 0, 1 at the last. The samples are 32, doubled for each quarter of the roughness. |
| Diffuse filter | `generate_irradiance_map` | Finds the irradiance of a 32 by 32 face with 1024 samples. |

The diffuse light is that map of irradiance, as Bevy makes it. Bevy v0.20.1 has no spherical harmonics for the
diffuse light, so the gem has none.

The intensity is 1, because the sky is in nits.

## The maps

Magic has no cube textures and no texture arrays. So each map is six faces side by side in a 2D texture, in the order
of a cube texture: +X, -X, +Y, -Y, +Z, -Z. A face's UVs are those of Bevy's `dir_to_cube_uv`.

- The environment has the sky cube at level 0, and its full mip chain. A level halves each face, so the faces stay
  apart down to one texel.
- The diffuse map is one texture. Each face is 32 texels, with a border.
- The specular map has a texture for each mip level. Each face of level n is the cube's size divided by 2 to the n,
  with a border.

### No seams

A sample at a face's edge must blend with the next face, as a cube texture's seamless filtering does. Each face of a
filtered map has a border of one texel all round. The filter fills each border texel with the light of its own
direction, just past the face's edge. So the shading samples each map with one bilinear sample, and the faces
meet with no seam. For the specular map, it blends the two levels round the wanted level, as a cube texture's linear
mip filter does.

The filter reads the environment as Bevy reads its texture array, with a sampler that clamps: in each level, it
clamps the UV to the centres of the face's edge texels.

## The directions

Bevy's world is right-handed with -Z forward, and its cube textures are left-handed. So Bevy negates the z of a world
direction before it samples a cube. Magic's world is left-handed, with +X right, +Y up and +Z forward. These are the
axes of a cube texture: from the cube's centre, the +Z face has +X to the right and +Y up. So the gem samples the maps
with the world direction as it is. Magic's sky has no rotation, so Bevy's view rotation is left out.

The sky cube has the layout of the maps. `sample_cube_dir` in `DeferredRendering/CubeFaces.slang` gives the world
direction of a texel of a face, as Bevy's `sample_cube_dir` does. The sky cube pass draws the sky of that direction
into the texel.

## Settings

The gem has no settings to change. Its `SkyState` gives the console the path `Sky`: `query Sky.Sun` prints the light
that lights the world, and `query Sky.Brightness` prints the factor of the light of the sky
([CLI](../../../../docs/CLI.md)). `SkyLight` keeps `CubeFaceSize`, the texels along an edge of a face of the sky cube,
as a constant of 256. The size must be a power of two, from 2 to 4096.

## Failures

The gem tells the frame when one of these stops a step. Then the step draws no sky, or gives no light of the sky:

- The sky's material does not load: `RenderFailure.Resource`.
- The material's shader is not `Sky/ProceduralSky`: `RenderFailure.Pass`.
- A shader of the gem is not built: `RenderFailure.Shader`.
- A texture or a buffer is not made, or the upload ring has no room: `RenderFailure.Resource`.
