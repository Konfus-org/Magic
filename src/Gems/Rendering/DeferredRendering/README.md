# DeferredRendering

The DeferredRendering gem is the renderer. It makes the G-buffer of each view, draws the opaque and masked surfaces
into it, and lights them in one full-screen pass. It then lights the two nearest transparency layers of each pixel
over them. It is a port of the prepass, the deferred lighting, the clustered lights and the order-independent
transparency of Bevy v0.20.1 (MIT or Apache-2.0). The notices name each file.

## How it plugs in

`Renderer` has three steps. The first runs one time for each frame, and the others one time for each view.

- `IRender<GpuWorld, WorldLights>` writes a row for each point, spot and rect light of the world, and gives the
  `WorldLights`.
- `IRender<DrawInputs, GBuffer>` takes the `RenderView`, the `GpuWorld` and the `DrawLists` that the culling kept.
  It makes the targets `Final`, `Normal`, `Motion`, `Albedo`, `Metallic` and `Emission` at the size of the view, and
  records the prepass and the transparency list. It gives the `GBuffer`: the targets, the constants of the view, and
  its transparency layers when a surface appended one. The targets live only in the frame.
- `IRender<LightInputs, Picture>` takes the `GBuffer`, the `GpuWorld`, the `WorldLights` and the `DrawLists`. It
  also takes the `EnvironmentLight` and the `ReflectionProbes` when gems make them. It lights the surfaces and the
  layers into `GBuffer.Final`, and gives the `Picture`. A reflection probe gives only specular light, to the surfaces
  within its radius that it sees.

A gem that reads or writes one of the renderer's images takes the `GBuffer` and references this gem. The gem also
has what those gems share: the surface images (`SurfaceImages`), the depth-only shaders of a caster
(`DepthShaders`), the lookup table of an asset (`LookupTable`, `GpuLookupTable`), the filter of a cube of light by
roughness (`EnvironmentFilter`) and the stages of the renderer (`DeferredStage`).

The light step reads the images of the surfaces, which other gems write: `EnvironmentVisibility`, `AmbientLight`,
`AmbientFloor`, `DirectionalVisibility`, `LocalLightVisibility` and `SurfaceOcclusion`.

## Passes

The draw step records these passes:

1. `Prepass <material>`: one pass of indirect draws for each opaque or masked batch. The batches of the early list
   draw in `DeferredStage.PrepassEarly`, and the batches of the late list in `DeferredStage.PrepassLate`. The name of a
   masked batch has `masked` in it, and the name of a two-sided batch ends with `two-sided`. Each pass writes the
   five targets and the view's `Depth`. The first pass clears them.
2. `Clear`: only for a view with no opaque or masked batch. It clears the targets and draws nothing.
3. `Append transparency`, in `DeferredStage.Lighting`: one pass of indirect draws for each transmissive or transparent
   batch, with the draws of the late list. A draw tests the opaque depth and writes no target. Each fragment appends
   its surface row to the list of its pixel.
4. `Resolve layers`, in `DeferredStage.Lighting`: a compute pass over the tiles of 8 by 8 pixels that a fragment
   touched. It keeps the two nearest rows of each pixel as its layers.

The light step records these passes:

1. `Light surfaces`, in `DeferredStage.Opaque`: one full-screen draw that lights each surface of the G-buffer and adds
   its emissive light. It is the first draw into `Final`, so it clears it.
2. A copy of `Final` into `Transmission background`, the picture that the layers refract.
3. `Light layer 2`: lights the far layer and composes it over the picture.
4. `Copy far tiles`: a compute pass that copies the tiles of the far layer into the background again.
5. `Light layer 1`: lights the near layer and composes it over the picture.

Passes 2 to 5 of the light step run in `DeferredStage.Transmissive`, and only for a view with a transparency layer.

## Lights

- The gem puts the world's point, spot and rect lights into the clusters of each view on the CPU, each frame. The
  clusters are Bevy's default: 4096 clusters in 24 slices, the first 5 m deep. A light is in each cluster that the
  sphere of its range touches, and a spot light only in the clusters that its cone touches.
- A rect light is a rectangle that gives light from one side, the +Z of its entity. The lighting integrates it with
  linearly transformed cosines, as Bevy's `rect_light` does: the diffuse light is Lambert's, and the specular light
  is the GGX lobe from a table. It has no texture. Its shadow is a channel of `LocalLightVisibility`, as the shadow
  of a point light is. The [ShadowMaps](../ShadowMaps/README.md) gem casts it from the centre of the rectangle.
  Bevy's rect light has no shadow, so that part is Magic's own.
- The table of the rect lights is `Resources/Luts/ltc.ktx2`: Bevy's `crates/bevy_pbr/src/ltc/ltc.ktx2`, with its
  Zstandard supercompression taken off, because .NET has no Zstandard decoder. `Importer` reads it into a
  `LookupTable`. The lighting copies it into a 3D texture of two slices one time, and only when the world has a
  rect light. Bevy's texture is a 2D array of two layers, which Magic's textures do not have. The shader reads a
  layer at the centre of its slice, so it gets the same texels.
- While the table is not on the GPU, the clusters hold no rect light. If the table does not load, the frame reports
  that the rect lights give no light.
- The lighting takes one directional light, the one that lights the world.
- Without the `EnvironmentLight`, no light of the sky reaches a surface.
- Where a point does not see the sky (the green of `EnvironmentVisibility`), a smooth surface reflects the room light
  fill in place of the sky: the mean light of the view's picture in the frames before, of its top half above the
  horizon and of its bottom half below it (`RoomLight.cs`), and a glow towards each point and spot light. It has the
  colour and the brightness of the room, but no shape of it: an emissive surface reflects only through a light that
  the scene places in it.

## Transparency

- The list has a pool of 2 rows for each pixel of the view. A fragment that finds the pool full is dropped. The gem
  reads the count of each view each 60 frames, and logs a warning when the count of dropped fragments changes.
- A row past the two nearest of its pixel is not drawn.
- The transmissive and transparent surfaces write no depth and no motion.
- The culling keeps the instances of these batches that are in the frustum and that the depth of the early prepass
  does not hide, at their level of detail. The list has no order, so the order of the draws does not show.

## Settings

`DeferredRenderingSettings` is in the `Rendering` category. `query Rendering` lists it.

| Setting | Default | What it sets |
| --- | --- | --- |
| `AmbientLuminance` | 0 | The light that reaches each surface from all around, in nits |
| `IsAmbientFloorLit` | `true` | The ambient floor follows the light of the brightest directional light |
| `AmbientFloorShare` | 0.0095 | The nits of the floor for each lux that this light gives the ground |
| `AmbientFloor` | 0.2 | The fixed floor in nits, when `IsAmbientFloorLit` is off |
| `AmbientFloorColor` | 1, 1, 1 | The colour of the floor |

## Debug views

The gem registers these views with the owner `DeferredRendering`: `Albedo`, `Normal`, `Roughness`, `Metalness`,
`Occlusion`, `IndirectDiffuse`, `Emissive`, `LightingOnly` and `LayerCount`.

- The pass `Light surfaces` draws each view but `LayerCount`, in place of the light. It also draws the views of
  other gems that give a `SurfaceDebugView`.
- `LayerCount` has a pass of its own, `Show layer count`, in `DeferredStage.Resolve`. It records only while the view
  shows.

## Shader modules

| Module | Holds |
| --- | --- |
| `DeferredRendering/Prepass.slang` | The pixel shaders of the prepass, one for an opaque material and one for a masked material |
| `DeferredRendering/Lighting.slang` | The deferred lighting of the surfaces, and the light of one surface, which the layers also use |
| `DeferredRendering/Transparency.slang` | The transparency list, its resolve, the draw of a layer, the copy of the far tiles and the layer count |
