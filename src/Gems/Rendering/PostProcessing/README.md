# PostProcessing

The PostProcessing gem applies the effects of the world's `PostProcessing` components, and takes the HDR picture of
each view to the picture for the display. An effect is a material. Its shader implements one of three contracts:

| Contract | Where the effect holds | Who applies it |
| --- | --- | --- |
| `IPointEffect` | At each point of the world inside its volume | The `VolumeEffects` part, at each surface of a view, before the light |
| `IPixelEffect` | On the picture of a view, by the weight at the camera | The `Renderer` part, one pass for each effect |
| `ICameraEffect` | At the camera of a view: params and no code | The part that owns the params, such as the bloom |

The post effects are a port of Bevy v0.20.1 (MIT or Apache-2.0): the auto exposure of `bevy_post_process`, its bloom,
and the AgX tonemap of `bevy_core_pipeline`.

## How it plugs in

The gem has two parts.

`VolumeEffects` has three steps:

- The world step runs one time for each frame. It collects the effects of the world's volumes from Core's frame, and
  asks the shader compiler which contract each effect's shader implements.
- `IRender<RenderView, CameraView>` runs for each view. It blends the pixel effects and the camera effects at the
  view's camera, and uploads a row for each point effect that the view sees.
- `IRenderFrom<VolumesViewInputs>` runs for each view after the renderer drew it. One pass, "Volumes of the
  surfaces", writes the gem's point effects at each surface into the renderer's surface images
  (`SurfaceImages.cs`), for the opaque surface and each transparency layer. The pass runs only for an effect that
  the view sees.

`Renderer` implements `IRender<PostInputs, Picture>`. It runs one time for each view, after a renderer lights the
view.

- `PostInputs` holds the `CameraView` and the newest `Picture` of the view: that of a temporal gem when one made
  it, otherwise that of the lighting.
- The source is `Picture.Hdr` at `Picture.Size`. After a temporal gem that is `RenderView.OutputSize`. Otherwise it
  is `RenderView.Size`, which the tonemap stretches over the output size.
- The step returns the `Picture` with its `Display`: an `R16G16B16A16Sfloat` texture at `RenderView.OutputSize`,
  linear, 0 to 1. Core's output encodes it into the window or the render texture.
- The camera's exposure (EV100) is already in the source, as in Bevy. The auto exposure adds its stops in the
  tonemap, as Bevy's `color_grading.exposure`.
- Until the LUT has loaded and the shaders are built, the step returns nothing, and Core's output shows the
  HDR picture.

## Point effects

Each Core `PostProcessing` names its effect materials and its `Shape`. With a box or a sphere, the component is a
volume, and the effects hold inside its shape. With `Everywhere`, they hold everywhere, under each volume.

The gem uploads a row for each point effect of each volume that a view sees: where the volume is, and the params of
the material. The rows of one effect are in order of `Priority`, the lowest first. A shader reads an effect at a point
with `GetPointEffect`. Each volume moves the params towards its own by its weight: 1 at `BlendDistance` or more
inside its shape, down to 0 at its surface. `PostProcessing.GetWeight` of Core gives the same weight on the CPU.

`SkyOcclusionEffect` scales the sky's diffuse and specular light, on top of the sky occlusion gem's map. The gem
writes it into the red and green of `EnvironmentVisibility`, and the sky occlusion gem multiplies its map into each
channel. The sky occlusion gem writes after this gem in any order of the gems, because its passes run in a later
stage, so it skips the march where the volumes leave none of the sky's light. The renderer's light applies the image
to each surface. The screen-space reflections scale the sky's light
where a ray misses in the same way. The blue channel, the light that a surface lets through, takes the map only.

Each roofed room needs a volume with `SkyOcclusionEffect`. The sky occlusion map holds heights only, so it cannot
tell a room from the ground under an eave. It takes each roof as thin, so that the ground under an eave has the sky's
light, and a room with no volume has that light too.

The blend is inside the shape, so place the boxes of `SkyOcclusionEffect` by these rules:

- A face that ends in a wall is at least `BlendDistance` past the wall's inner face, and in front of its outer face.
  A face nearer than that lets part of the sky's light onto the inner face.
- Two boxes that meet overlap by at least `BlendDistance`. Where both blends fall on one point, each lets part of the
  sky through, and the parts multiply: two half weights leave a quarter of the sky's light.
- No face comes out through a roof or a wall, or the outside loses the sky's light.

`AmbianceEffect` sets the ambiance inside a volume, or everywhere with no volume: a `color`, a `luminance` in nits,
and a floor in nits, the least light. The ambient occlusion darkens both. The floor is `share` nits for each lux
that the world's light gives the ground, clamped from `floor` to `ceiling`: a `share` of 0 gives a fixed floor, and a
room that the sun lights only through its door and windows takes a small share. The gem writes it into
`AmbientLight` and `AmbientFloor`, which the renderer's light reads. At a point, both take the place of the
renderer's by the weight of the effect there. A value that a material leaves out takes the initializer of the shader,
which is 0 for each value but the colour: a ceiling of 0 gives no floor, so a material sets it. With the renderer's
`Rendering.IsAmbientFloorLit` off, as in the visual tests, the fixed floor holds everywhere and the ambiance's floor
does not apply. The `Volumes` domain and the cabin's room of MountainCabin show them.

An effect whose shader does not implement `IPointEffect` is not a point effect and has no rows. The gem blends its
params at the camera of each view (`CameraView.CameraEffects`), for the part or the gem that applies it.

At most 64 volumes of one effect apply in a view (`MaxPointVolumes` of `VolumeEffects`), as each pixel tests each
one. The limit counts the volumes that the view sees. A view that sees more keeps the 64 of the highest priority,
which apply over the others, and the gem logs a warning one time.

## Pixel effects

The gem runs the pixel effects of Core's `PostProcessing` components: each effect material whose shader implements
`IPixelEffect` of the shader library (`Effect/IPixelEffect.slang`). `VolumeEffects` gives each view the effects
that hold at its camera, with their params as the volumes there blend them and with their weight
(`CameraView.CameraEffects`). A `PostProcessing` with the shape `Everywhere` holds everywhere, at a weight of 1.

Each effect is one compute pass, `ApplyPixelEffect` of `PostProcessing/PixelEffect.slang`, generic over the effect's
struct. It reads the HDR picture, and writes the effect's colour mixed with the picture's by the weight. So an effect
fades in over the volume's `BlendDistance` as the camera goes in. The passes run in the order that the volumes first
name the effects, before the auto exposure, the bloom and the tonemap, which then read the last picture. An effect
whose shader does not build is left out, with a line in the failure banner.

The gem has two effects:

| Effect | What it does |
| --- | --- |
| `PostProcessing/TintEffect.slang` | Multiplies each pixel's colour by a colour |
| `PostProcessing/VignetteEffect.slang` | Darkens the picture towards its corners by the cos^4 law of a lens |

## Camera effects

The auto exposure, the bloom and the tonemap are the gem's own chain of passes, not pixel effects. A volume sets the
values of the bloom and of the auto exposure with a camera effect: a material whose shader implements `ICameraEffect`
(`Effect/ICameraEffect.slang`), which has params and no code.

| Effect | What its params set |
| --- | --- |
| `PostProcessing/BloomEffect.slang` | The bloom's intensity, boost, high pass and threshold |
| `PostProcessing/AutoExposureEffect.slang` | The eye's range, filter, speeds and transition distance |

Outside each volume that has the effect, the defaults of the effect's shader hold. `Renderer` keeps a copy of them.
At the camera of a view, each value moves from its default towards the volumes' value by the weight of the effect
there, so the bloom and the adaptation change smoothly as the camera goes in. A param that the `.mat` does not set
has its default. The composite mode, the largest mip and the compensation curve are constants of the gem.

## Passes

All passes are compute passes in the gem's own stage, after the renderer's resolve and before Core's output.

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
   encoded colour then goes from the black level (#08080A, a near black with eigengrau's blue) to 1, in place of from
   0 to 1, so no pixel is pure black. This step is Magic's. It adds no light to the scene.

The exposure buffer of each view lasts across frames. It starts again from 0 stops (Bevy's initial state) when the
buffer is new, after a flush, and after a frame that left out a pass that writes it. A new world flushes, so it takes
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

The gem keeps these as constants: a compensation of -2.5 stops at each light (Bevy's is empty), the additive
composite mode, a largest bloom level of 512 texels, and the black level of #08080A.

The metered range is in stops of the exposed light. With the camera at EV100 9.7, -8 to 8 holds most of a sunlit
scene. A scene darker than -8, about 3.9 nits, meters as -8, so the eye opens by 8 stops at most: a room that only a
fire lights stays dark until a gem makes bounce light. A limit of -12 lifted such a room, but it failed many visual
tests: the brighter dark rooms showed far more grain and contrast than Blender Cycles, day and night.

## The LUT

`Resources/Luts/AgX-default_contrast.ktx2` is Bevy's
`crates/bevy_core_pipeline/src/tonemapping/luts/AgX-default_contrast.ktx2`, with its Zstandard supercompression taken
off, because .NET has no Zstandard decoder. The header, the data format descriptor and the texels are the same.
The importer of the DeferredRendering gem reads it into a `LookupTable`, and the renderer copies it into a 3D texture
one time.

## Differences from Bevy

- The passes are compute passes, in place of full-screen draws. The last upsample of the bloom is in the tonemap pass,
  in place of a draw into the main texture.
- No metering mask: each pixel has the weight of Bevy's default mask.
- A step of the auto exposure ends at its target at most. In Bevy, it goes past the target after a long frame.
- Only the uniform-scale bloom: no `scale` setting. The bloom texture is `R16G16B16A16Sfloat`, as Magic has no
  `Rg11b10Ufloat`.
- Only the AgX tonemap, with Bevy's default color grading.
- In `ComputeHistogram`, only the first 64 threads add to the global histogram. In Bevy, threads 64 to 255 index past
  the 64 bins, and WGSL clamps the index to bin 63.

The comment at the top of each ported file lists its changes. `THIRD-PARTY-NOTICES.md` holds the licences.
