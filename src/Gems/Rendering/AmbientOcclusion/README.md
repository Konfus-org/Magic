# AmbientOcclusion

The AmbientOcclusion gem finds how much of the light from all around reaches each pixel of each view. It is a port
of Intel's XeGTAO 1.30 (MIT), which is based on GTAO: Jimenez et al., "Practical Real-Time Strategies for Accurate
Indirect Occlusion", 2016. A renderer reads the result when it shades the ambient, sky and bounced light.

## How it plugs in

`Renderer` implements `IRenderFrom<OcclusionInputs>`. It runs one time for each view, after the deferred renderer
draws the view's surfaces.

- `OcclusionInputs` holds the `GBuffer` of the deferred renderer, and the `TemporalJitter` of a temporal gem when
  one blends the frames.
- The last pass, `Occlusion of the surfaces` (`Surfaces.slang`), writes the renderer's `SurfaceOcclusion` image:
  for the opaque surface and each transparency layer, the bent normal in the world and the visibility, brought from
  half size to the pixel with the depth weights of Filament's `evaluateSSAO`. The shading reads the image. Without
  this gem, nothing is occluded.

## Passes

All passes are compute passes in `DeferredStage.Lighting`, after the prepass. They are those of `vaGTAO::Compute`.

```mermaid
flowchart LR
    D[Prepass depth] --> P[CSPrefilterDepths16x16]
    P -->|view depth, 5 levels| M[CSGTAOMedium]
    N[Prepass normal] --> M
    M -->|AO term, edges| L[CSDenoiseLastPass]
    L --> O[Ambient occlusion and bent normal, R8G8B8A8_UNORM]
    O --> S[Occlusion of the surfaces]
    S --> I[SurfaceOcclusion image]
```

1. `CSPrefilterDepths16x16` turns the reversed depth into view-space depth (`near / depth`), in 5 levels.
2. `CSGTAOMedium` is the main pass with XeGTAO's Medium preset: 2 slices of 2 steps on each side, 8 samples for each
   pixel. It also writes the edges for the blur. It reads the prepass normal and turns it into view space. With
   `XE_GTAO_COMPUTE_BENT_NORMALS` it also finds the bent normal, the direction along which the unoccluded light comes
   in (GTAO's "Algorithm 2").
3. `CSDenoiseLastPass` blurs the term one time, keeps to the edges and writes the output.
4. `WriteSurfaceOcclusion` writes the term at each surface into `SurfaceOcclusion`, at the view's size.

The noise turns each frame only when a temporal gem gives a jitter, as XeGTAO does with TAA.

## Settings

The gem has no settings. `Renderer` keeps XeGTAO's `GTAOSettings` defaults as constants: `Radius` 0.5 m,
`RadiusMultiplier` 1.457, `FalloffRange` 0.615, `SampleDistributionPower` 2, `FinalValuePower` 2.2,
`DepthMipSamplingOffset` 3.3, and one denoise pass. The thin occluder compensation, 0, is a constant of
`XeGTAO.slang`.

## Differences from XeGTAO

- Magic has no 16-bit types, so the gem uses XeGTAO's 32-bit paths: `XE_GTAO_FP32_DEPTHS` with an R32 depth
  texture, and `XE_GTAO_USE_HALF_FLOAT_PRECISION 0`.
- The heap has storage images of floats only. So the AO terms are R8G8B8A8_UNORM images, one channel for each byte
  that XeGTAO packs into an R32_UINT: the bent normal * 0.5 + 0.5, then the visibility. The denoise gathers each
  channel on its own.
- The Hilbert index is computed in the shader. XeGTAO's look-up texture is R16_UINT, which Magic does not have.
- There are no normals from the depth, no ray traced reference and none of XeGTAO's debug views. The gem registers
  two views of its own, `AmbientOcclusion.Raw` and `AmbientOcclusion.BentNormal`, which the shading draws from the
  image.

## How the shading uses it

`DeferredRendering/Occlusion.slang` reads the visibility and the bent normal from the image, as XeGTAO's sample
does (Filament, Apache-2.0):

- The diffuse occlusion is Bevy's `ssao_multibounce` of the visibility.
- The sky's diffuse light is read along `normalize(N + bent normal)`, as the sample's `evaluateIBL` does.
- The specular occlusion is the sample's `SpecularAO_Cones`: the part of the cone of the reflection, as wide as the
  roughness, inside the cone of the visibility around the bent normal (Jimenez et al. 2016). It replaces Bevy's
  Lagarde term.
- XeGTAO has no half-resolution option. The gem runs its passes at half the view's size, as Filament's default
  `AmbientOcclusionOptions::resolution` of 0.5: the prefilter takes each second pixel of the depth, and the main
  pass the normal of the same pixel. The last pass brings the result to each pixel with the depth weights of
  Filament's `evaluateSSAO`: a pixel of the texture that is 0.05 m or more in depth from a surface 1 m away has no
  weight. This distance grows with the depth of the surface. At 1920 x 1080 the passes take 0.14 ms in place of
  0.53 ms.

## Cost

XeGTAO's README gives the High preset at about 0.56 ms at 1920 by 1080 on an RTX 2060, with 16-bit math and
depths. It gives Medium at about 2/3 of High, and 16-bit math 5 to 20 % faster. The Hilbert index in the shader costs
about 7 %. So at full size expect about 0.4 to 0.5 ms at 1920 by 1080 on an RTX 2060, and about 1.6 to 1.8 ms on a
GTX 1050. The gem runs XeGTAO's passes at half size, on a quarter of the pixels.

The textures of one view at 1920 by 1080 take about 7.4 MB at half size: 2.8 MB of depths, 4.1 MB of the working
term and the output, and 0.5 MB of edges.
