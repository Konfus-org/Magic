# PostEffects

The PostEffects gem takes the HDR picture of each view to the picture for the display. It is a port of Bevy v0.20.1
(MIT or Apache-2.0): the auto exposure of `bevy_post_process`, its bloom, and the AgX tonemap of
`bevy_core_pipeline`.

## How it plugs in

`Renderer` implements `IRender<PostInputs, DisplayPicture>`. It runs one time for each view, after the forward
renderer draws the view.

- `PostInputs` holds the `ForwardView`, its `LitPicture`, and the `ResolvedPicture` of a temporal gem when one made
  it.
- The source is `ResolvedPicture.Color` at `ForwardView.OutputSize` when it is there. Otherwise it is
  `LitPicture.Color` at `ForwardView.Size`, which the tonemap stretches over the output size.
- The step returns a `DisplayPicture`: an `R16G16B16A16Sfloat` texture at `ForwardView.OutputSize`, linear, 0 to 1.
  The forward renderer encodes it into the window or the render texture.
- The camera's exposure (EV100) is already in the source, as in Bevy. The auto exposure adds its stops in the
  tonemap, as Bevy's `color_grading.exposure`.
- Until the LUT has loaded and the shaders are built, the step returns nothing, and the forward renderer shows the
  lit picture.

## Pixel effects

The gem runs the pixel effects of Core's `PostProcessing` components: each effect material whose shader implements
`IPixelEffect` of the shader library (`Effect/IPixelEffect.slang`). The forward renderer gives each view the effects
that hold at its camera, with their params as the volumes there blend them and with their weight
(`ForwardView.CameraEffects`). A `PostProcessing` with no `Volume` holds everywhere, at a weight of 1.

Each effect is one compute pass, `ApplyPixelEffect` of `PostEffects/PixelEffect.slang`, generic over the effect's
struct. It reads the HDR picture, and writes the effect's colour mixed with the picture's by the weight. So an effect
fades in over the volume's `BlendDistance` as the camera goes in. The passes run in the order that the volumes first
name the effects, before the auto exposure, the bloom and the tonemap, which then read the last picture. An effect
whose shader does not build is left out, with a line in the failure banner.

The gem has two effects:

| Effect | What it does |
| --- | --- |
| `PostEffects/TintEffect.slang` | Multiplies each pixel's colour by a colour |
| `PostEffects/VignetteEffect.slang` | Darkens the picture towards its corners by the cos^4 law of a lens |

## Camera effects

The auto exposure, the bloom and the tonemap are the gem's own chain of passes, not pixel effects. A volume sets the
values of the bloom and of the auto exposure with a camera effect: a material whose shader implements `ICameraEffect`
(`Effect/ICameraEffect.slang`), which has params and no code.

| Effect | What its params set |
| --- | --- |
| `PostEffects/BloomEffect.slang` | The bloom's intensity, boost, high pass and threshold |
| `PostEffects/AutoExposureEffect.slang` | The eye's range, filter, speeds and transition distance |

Outside each volume that has the effect, the defaults of the effect's shader hold. `Renderer` keeps a copy of them.
At the camera of a view, each value moves from its default towards the volumes' value by the weight of the effect
there, so the bloom and the adaptation change smoothly as the camera goes in. A param that the `.mat` does not set
has its default. The composite mode, the largest mip and the compensation curve are constants of `Renderer`.

## Passes

All passes are compute passes in `ForwardStages.PostEffects`.

```mermaid
flowchart LR
    P[Lit or resolved picture] --> X[ApplyPixelEffect, one for each effect]
    X --> S[Source, HDR]
    S --> H[ComputeHistogram]
    H -->|64 bins| A[ComputeAverage]
    A -->|exposure in stops| T[Tonemap]
    S --> F[DownsampleFirst]
    F -->|level 0| D[Downsample, levels 1 to 7]
    D --> U[Upsample, levels 6 to 0]
    U -->|level 0| T
    S --> T
    L[AgX LUT, 32 cubed] --> T
    T --> O[Display picture]
```

1. `ComputeHistogram` sorts the luminance of each pixel into 64 bins, in log2 steps from the effect's `MinEv` to
   its `MaxEv`.
2. `ComputeAverage` averages the bins between the two filter parts. It moves the view's exposure towards the
   negative of the average, plus the compensation curve, at the adaptation speeds.
3. `DownsampleFirst` reads the source into level 0 of the bloom texture, `Bloom.MaxMipDimension` (512) texels high, with
   Jimenez's 13 taps (Call of Duty, 2014) and Karis's average. The Karis average stops single bright pixels from
   making a halo around bright emissive surfaces.
4. `Downsample` reads each level into the next with the 13 taps.
5. `Upsample` reads each level with a 3 by 3 tent and blends it into the level above, with the blend factor of
   Bevy's `compute_blend_factor`.
6. `Tonemap` blends level 0 of the bloom into the source, multiplies by 2 to the power of the exposure, and applies
   AgX: Bevy's `applyAgXLog`, then the 32 by 32 by 32 LUT. It adds Bevy's deband dither. The
   encoded colour then goes from eigengrau (#16161D) to 1, in place of from 0 to 1, so no pixel is pure black. This
   step is Magic's. It adds no light to the scene.

The exposure buffer of each view lasts across frames. It starts again from 0 stops (Bevy's initial state) when the
view resets (`ForwardView.IsReset`), and when the view's last frame did not record the passes. So a new world takes
the exposure of its own first frames.

## Settings

The gem has no settings. The bloom and the eye's adaptation take the values of `BloomEffect` and
`AutoExposureEffect` where a volume sets them, and else those effects' defaults: Bevy's `AutoExposure::default()` and
`Bloom::OLD_SCHOOL`. Bevy's default `Bloom::NATURAL` blooms all light, so a bright doorway seen from a dark room veiled
the whole room. The threshold is of the light after the auto exposure, where middle grey is 0.18, as Bevy's is of a
picture that its camera exposure has scaled: the first downsample divides it by the adapted exposure.

| Value | Default | Bevy |
| --- | --- | --- |
| `minEv`, `maxEv` | -8, 8 | `range` |
| `filterLow`, `filterHigh` | 0.1, 0.9 | `filter` |
| `speedBrighten`, `speedDarken` | 3, 1 | `speed_brighten`, `speed_darken` |
| `transitionDistance` | 1.5 | `exponential_transition_distance` |
| `intensity` | 0.05 | `intensity` |
| `lowFrequencyBoost` | 0.7 | `low_frequency_boost` |
| `lowFrequencyBoostCurvature` | 0.95 | `low_frequency_boost_curvature` |
| `highPassFrequency` | 1 | `high_pass_frequency` |
| `threshold`, `thresholdSoftness` | 0.6, 0.2 | `prefilter` |

The renderer keeps these as constants: a compensation of -2.5 stops at each light (Bevy's is empty), the additive
composite mode, a largest bloom level of 512 texels, and the black level of eigengrau.

The metered range is in stops of the exposed light. With the camera at EV100 9.7, -8 to 8 holds most of a sunlit
scene. A scene darker than -8, about 3.9 nits, meters as -8, so the eye opens by 8 stops at most: a room that only a
fire lights stays dark until a gem makes bounce light. A limit of -12 lifted such a room, but it failed many visual
tests: the brighter dark rooms showed far more grain and contrast than Blender Cycles, day and night.

## The LUT

`Resources/Luts/AgX-default_contrast.ktx2` is Bevy's
`crates/bevy_core_pipeline/src/tonemapping/luts/AgX-default_contrast.ktx2`, with its Zstandard supercompression taken
off, because .NET has no Zstandard decoder. The header, the data format descriptor and the texels are the same.
`Importer` reads it into a `TonemappingLut`, and the renderer copies it into a 3D texture one time.

## Differences from Bevy

- The passes are compute passes, in place of full-screen draws. The last upsample of the bloom is in the tonemap pass,
  in place of a draw into the main texture.
- No metering mask: each pixel has the weight of Bevy's default mask.
- Only the uniform-scale bloom: no `scale` setting. The bloom texture is `R16G16B16A16Sfloat`, as Magic has no
  `Rg11b10Ufloat`.
- Only the AgX tonemap, with Bevy's default color grading.
- In `ComputeHistogram`, only the first 64 threads add to the global histogram. In Bevy, threads 64 to 255 index past
  the 64 bins, and WGSL clamps the index to bin 63.

The comment at the top of each ported file lists its changes. `THIRD-PARTY-NOTICES.md` holds the licences.
