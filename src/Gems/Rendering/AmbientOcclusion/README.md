# AmbientOcclusion

The AmbientOcclusion gem finds how much of the light from all around reaches each pixel of each view. It is a port
of Intel's XeGTAO 1.30 (MIT), which is based on GTAO: Jimenez et al., "Practical Real-Time Strategies for Accurate
Indirect Occlusion", 2016. The forward renderer reads the result when it shades the ambient, sky and bounced light.

## How it plugs in

`Renderer` implements `IRender<OcclusionInputs, AmbientOcclusion>`. It runs one time for each view, after the
forward renderer makes the view.

- `OcclusionInputs` holds the `ForwardView`, and the `TemporalJitter` of a temporal gem when one blends the frames.
- The step returns the `AmbientOcclusion` record of ForwardRendering: the constants that
  `ForwardRendering/AmbientOcclusion.slang` reads, and the resources that the forward passes read.
- This gem fills `ForwardRendering/AmbientOcclusion.slang`. Its `get_surface_occlusion` loads the visibility at the
  pixel. It returns Bevy's `ssao_multibounce` for the diffuse light, and Bevy's specular occlusion from the
  visibility (Lagarde and Rousiers 2014).

## Passes

All passes are compute passes in `ForwardStages.Lighting`, after the prepass. They are those of `vaGTAO::Compute`.

```mermaid
flowchart LR
    D[Prepass depth] --> P[CSPrefilterDepths16x16]
    P -->|view depth, 5 levels| M[CSGTAOMedium]
    N[Prepass normals] --> M
    M -->|AO term, edges| X[CSDenoisePass, DenoisePasses - 1 times]
    X --> L[CSDenoiseLastPass]
    M -->|with 0 or 1 passes| L
    L --> O[Ambient occlusion and bent normal, R8G8B8A8_UNORM]
```

1. `CSPrefilterDepths16x16` turns the reversed depth into view-space depth (`near / depth`), in 5 levels.
2. `CSGTAOMedium` is the main pass with XeGTAO's Medium preset: 2 slices of 2 steps on each side, 8 samples for each
   pixel. It also writes the edges for the blur. It reads the prepass normal and turns it into view space. With
   `XE_GTAO_COMPUTE_BENT_NORMALS` it also finds the bent normal, the direction along which the unoccluded light comes
   in (GTAO's "Algorithm 2").
3. `CSDenoisePass` and `CSDenoiseLastPass` blur the term and keep to the edges. The last pass writes the output.

The noise turns each frame only when a temporal gem gives a jitter, as XeGTAO does with TAA.

## Settings

`AmbientOcclusionSettings` holds XeGTAO's `GTAOSettings`, with its defaults: `Radius` 0.5 m, `RadiusMultiplier`
1.457, `FalloffRange` 0.615, `SampleDistributionPower` 2, `ThinOccluderCompensation` 0, `FinalValuePower` 2.2,
`DepthMipSamplingOffset` 3.3 and `DenoisePasses` 1.

## Differences from XeGTAO

- Magic has no 16-bit types, so the gem uses XeGTAO's 32-bit paths: `XE_GTAO_FP32_DEPTHS` with an R32 depth
  texture, and `XE_GTAO_USE_HALF_FLOAT_PRECISION 0`.
- The heap has storage images of floats only. So the AO terms are R8G8B8A8_UNORM images, one channel for each byte
  that XeGTAO packs into an R32_UINT: the bent normal * 0.5 + 0.5, then the visibility. The denoise gathers each
  channel on its own.
- The Hilbert index is computed in the shader. XeGTAO's look-up texture is R16_UINT, which Magic does not have.
- There are no normals from the depth, no ray traced reference and no debug views.

## How the shading uses it

`ForwardRendering/AmbientOcclusion.slang` reads the visibility and the bent normal at each pixel, as XeGTAO's sample
does (Filament, Apache-2.0):

- The diffuse occlusion is Bevy's `ssao_multibounce` of the visibility.
- The sky's diffuse light is read along `normalize(N + bent normal)`, as the sample's `evaluateIBL` does.
- The specular occlusion is the sample's `SpecularAO_Cones`: the part of the cone of the reflection, as wide as the
  roughness, inside the cone of the visibility around the bent normal (Jimenez et al. 2016). It replaces Bevy's
  Lagarde term.
- XeGTAO has no half-resolution option. The gem runs its passes at half the view's size, as Filament's default
  `AmbientOcclusionOptions::resolution` of 0.5: the prefilter takes each second pixel of the depth, and the main
  pass the normal of the same pixel. The shading brings the result to its pixel with the depth weights of
  Filament's `evaluateSSAO`: a pixel of the texture that is 0.05 m or more from the surface in depth has no
  weight. At 1920 x 1080 the passes take 0.14 ms in place of 0.53 ms.

## Cost

XeGTAO's README gives the High preset at about 0.56 ms at 1920 by 1080 on an RTX 2060, with 16-bit math and
depths. It gives Medium at about 2/3 of High, and 16-bit math 5 to 20 % faster. The Hilbert index in the shader costs
about 7 %. So expect about 0.4 to 0.5 ms at 1920 by 1080 on an RTX 2060, and about 1.6 to 1.8 ms on a GTX 1050.

The textures of one view at 1920 by 1080 take about 19 MB: 11 MB of depths and 8 MB of R8 terms, edges and output.
