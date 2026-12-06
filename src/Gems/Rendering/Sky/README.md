# Sky

The Sky gem draws the world's sky for the forward renderer. It is a port of Godot's `ProceduralSkyMaterial`
(Godot commit 7c97c297, MIT): a gradient from the top of the sky to the horizon, a gradient of the ground under the
horizon, and the disc and halo of the sun or the moon.

## What it draws

The gem has two render steps:

| Step | Runs | Takes | Makes |
| --- | --- | --- | --- |
| The sky cube | Once a frame | `SkyCubeInputs(GpuScene)` | `SkyCube` |
| The sky behind a view | Once for each view | `SkyDrawInputs(ForwardView, GpuScene)` | Nothing |

- The sky cube is the sky in all directions, with no disc. The gem draws it again only when the sky or its light
  changes. Each new drawing adds one to `SkyCube.Version`. A gem that filters the sky's light, such as SkyLight, reads
  the cube.
- The sky behind a view is a port of Bevy's skybox (Bevy v0.20.1). It is a triangle over the whole view, in the stage
  `ForwardStages.Sky`. It tests the prepass depth and draws only where the depth is 0, where no surface is. It
  evaluates the sky along each pixel's ray, with the disc, and multiplies it by the view's exposure.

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
- The scene's sun keeps its full illuminance until it sets. So the sky keeps its light until the sun goes under the
  horizon, and then the moon's light darkens it.
- The halo blends towards the light's colour, with a luminance of 1 in the units of the sky's colours.
- The disc of the sun or the moon has its light's colour and luminance: its illuminance over the solid angle of its
  disc. The disc's angle is the light's `AngularSize`. A directional light in the `Default` mode has no disc and no
  halo.
- The sky behind a view is clamped to 65 504, the most that a half float holds, after the exposure. The sky cube is
  clamped to the same value.

## The sky cube's layout

The cube is six square faces side by side in one texture, in Bevy's `CUBEMAP_TYPE_SEQUENCE_HORIZONTAL` order: +X, -X,
+Y, -Y, -Z, +Z. `cubemap_uv` in `ForwardRendering/EnvironmentMap.slang` gives the UV of a world direction, as Bevy's
`cubemap_uv` does. `cubemap_direction` gives the direction of a face's UV. The directions are Magic's world
directions as they are.

## Settings

The gem has no settings. `Renderer` keeps `CubeFaceSize`, the texels along an edge of a face of the cube, as a constant
of 256.

## Failures

The gem tells the frame and draws no sky when:

- The sky's material does not load: `RenderFailure.Sky`.
- The material's shader is not `Sky/ProceduralSky`: `RenderFailure.Sky`.
- A shader of the gem is not built: `RenderFailure.Shader`.
- A texture or a buffer is not made, or the upload ring has no room: `RenderFailure.Resource`.
