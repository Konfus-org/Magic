# AmbientOcclusion

The AmbientOcclusion gem finds how much of the light from all around reaches each pixel of each view. It is a port of
CACAO 1.4 from AMD's FidelityFX SDK (MIT), which is based on Intel's ASSAO. A renderer reads the result when it shades
the ambient, sky and bounced light.

## How it plugs in

`Renderer` implements `IRenderFrom<GBuffer>`. It runs one time for each view, after the deferred renderer draws the
view's surfaces.

The last pass, `Occlusion of the surfaces` (`Surfaces.slang`), writes the renderer's `SurfaceOcclusion` image for the
opaque surface and each transparency layer. The image holds the normal of the surface in the world and the visibility.
The pass brings the visibility from half size to the pixel with the depth weights of Filament's `evaluateSSAO`. Without
this gem, nothing is occluded.

## Passes

All passes are compute passes in `DeferredStage.Lighting`, after the prepass. They run at half the view's size, as
CACAO's downsampled mode.

```mermaid
flowchart LR
    D[Prepass depth] --> P[PrepareDownsampledDepthsAndMips]
    P -->|view depth, 4 layers, 4 levels| G[GenerateQ2]
    N[Prepass normal] --> G
    G -->|AO term, edges| B[EdgeSensitiveBlur2]
    B --> A[Apply]
    A --> O[Ambient occlusion, R8_UNORM]
    P -->|view depth| S[Occlusion of the surfaces]
    N --> S
    O --> S
    S --> I[SurfaceOcclusion image]
```

1. `PrepareDownsampledDepthsAndMips` takes each second pixel of the depth, turns it into view-space depth
   (`near / depth`), and splits it into four layers. Each layer holds one pixel of each 2 by 2 pixels, in 4 levels.
2. `GenerateQ2` is CACAO's quality level High: 12 pairs of samples for each pixel. It also writes the edges of the
   depths and the normals for the blur.
3. `EdgeSensitiveBlur2` blurs each layer two times in one dispatch, and keeps to the edges.
4. `Apply` puts the four layers together.
5. `WriteSurfaceOcclusion` writes the visibility at each surface into `SurfaceOcclusion`, at the view's size.

The sample pattern is the same in each frame, so the result does not need a temporal gem.

## Settings

The gem has no settings. `Renderer` keeps CACAO's settings as constants. These differ from CACAO's defaults:

| Constant | Value | CACAO's default |
| --- | --- | --- |
| `Radius` | 0.55 m | 1.2 m |
| `ShadowStrength`, as `shadowMultiplier` | 0.6 | 1 |
| `ShadowPower` | 1 | 1.5 |

A larger radius or strength darkens corners and contacts more. CACAO's defaults make the corners of a room black.

## Differences from CACAO

- The four layers are the four quarters of one texture, as the heap has no texture arrays.
- Magic has no 16-bit types, so the gem uses CACAO's 32-bit path.
- `Apply` runs at half size, where CACAO has its bilateral upscale. The last pass does that work, for the transparency
  layers too.
- `Apply` writes the visibility as it is, where CACAO raises it to the power 2.2.
- The normals come from the prepass, so no pass prepares them.
- The adaptive quality level, its importance map and the lower quality levels are not here.

The header of `CACAO.slang` lists each change.

The gem registers one debug view, `AmbientOcclusion.Raw`, which the shading draws from the image.

## How the shading uses it

`DeferredRendering/Occlusion.slang` reads the image:

- The diffuse occlusion is Bevy's `ssao_multibounce` of the visibility. It dims the indirect diffuse light and the
  ambient floor.
- The specular occlusion is the part of the cone of the reflection, as wide as the roughness, inside the cone of the
  visibility around the normal (Jimenez et al. 2016). It dims the sky's reflection and the light of the reflections
  (`ReflectionLight`). It does not dim what the screen-space reflections find, or a surface with a perceptual roughness
  of 0.1 or less.

## Cost

At 1920 by 1080 on an RTX 3070 Ti Laptop GPU, the passes take 0.21 to 0.24 ms for the main view and a small view of a
reflection cube together. `GenerateQ2` and `Occlusion of the surfaces` take about 0.08 ms each.

The textures of one view at 1920 by 1080 take about 7.5 MB: 2.8 MB of depths, 4.2 MB of the AO term before and after
the blur, and 0.5 MB of the output.
