# Rendering

The rendering gems draw the world into the window. Core keeps the world on the GPU, makes the views, runs the steps
of the gems in order, manages the resources of the GPU, and shows each view. The renderer, `DeferredRendering`, lights
the opaque surfaces of each view in one deferred pass and its glass as two layers over them. The other gems add parts
of the picture: culling, levels of detail, impostors, shadows, ambient occlusion, the sky and its light, the effects
of the volumes, reflections, anti-aliasing, upscaling and the post effects. A project lists the gems that it wants in
its `.magic` file.

Core names no type, shader, stage or failure of a gem. A record, an image key or a shader module is in the gem that
makes it, and a gem that reads it references that gem. One exception: an input that an optional gem fills is in the
gem that reads it, such as `MeshLods` in GpuCulling and `EnvironmentLight` in DeferredRendering. A gem that is not
listed leaves its records out, and the steps that take them as optional inputs run without them.

```mermaid
flowchart LR
    DR[DeferredRendering] --> GC[GpuCulling]
    SM[ShadowMaps] --> DR
    SM --> GC
    SO[SkyOcclusion] --> DR
    SO --> GC
    IMP[Impostors] --> DR
    IMP --> GC
    LOD[LevelsOfDetail] --> GC
    AO[AmbientOcclusion] --> DR
    SSR[ScreenSpaceReflections] --> DR
    TAA[TemporalAntiAliasing] --> DR
    SKY[Sky] --> DR
    PP[PostProcessing] --> DR
```

Each arrow is a reference. Each gem also references Core. A second renderer brings its own records, and the gems
that draw into it reference it.

Core's part is in `src/Core/Graphics/`. Each folder is an area, with the namespace `Magic.Graphics.<Folder>`:

| Folder | Holds |
| --- | --- |
| `Api/` | What a GPU provider gives and gets: `IGraphicsApi`, the handles, the descriptions, the commands of a frame |
| `Resources/` | The resources of the GPU by name (`GpuResources`), and the meshes, textures and materials of the assets on the GPU |
| `Shaders/` | `IShaderCompiler` and the entries that it compiles |
| `Graph/` | The `RenderGraph` that the steps record their passes into, Core's stages, and the images of a view |
| `Steps/` | The forms of a render step (`IRender`), the frame that a step gets, and the order of the steps |
| `Worlds/` | The world on the GPU: its instances, meshes and batches, the lists of its lights and volumes, and the rows of it that the shaders read |
| `Views/` | The views of the frame: their depth, matrices and rows, and the jitter of a view |
| `Output/` | What shows each view in the window: the `Picture`, the output, the debug views and the failure banner |

Most features are ports of a named source with a permissive licence. The source, its version and its licence are in
the first comment of each ported shader, and in the `THIRD-PARTY-NOTICES.md` of its gem. A change from the source is
in a "Changes from the source" list in that comment.

## Steps

Each gem that records passes has a `Renderer` with one or more render steps. Core runs a step after the steps that
make its inputs. A step that takes `RenderViews`, or the output of such a step, runs one time for each view of the
frame.

Core's view step makes each view's `RenderView`: its depth, its row and its matrices. The `VolumeEffects` part of
the PostProcessing gem makes its `CameraView`: the pixel effects and the camera effects at its camera, and the point
effects that it sees. `DeferredRendering` makes the `GBuffer` of the view, draws the prepass and the transparency
list into it, lights it, lights the glass's layers over the lit picture, and gives the `Picture`. A later step that
takes the `Picture` gives a newer one: TemporalAntiAliasing resolves it, and PostProcessing adds the picture for the
display. Core's output shows the newest `Picture` of each view, or a debug view.

```mermaid
flowchart LR
    World[Core world] -- GpuWorld --> Views[Core views]
    Views -- RenderViews --> CoreView[Core view]
    Jitter[TemporalAntiAliasing jitter] -- TemporalJitter --> CoreView
    CoreView -- RenderView --> Effects[PostProcessing effects]
    World -- GpuWorld --> Lights[DeferredRendering lights]
    World -- GpuWorld --> Lod[LevelsOfDetail]
    World -- GpuWorld --> Imp[Impostors]
    World -- GpuWorld --> Cube[Sky cube]
    CoreView -- RenderView --> CasterViews[ShadowMaps views]
    Lights -- WorldLights --> CasterViews
    CoreView -- RenderView --> Above[SkyOcclusion view]
    CoreView -- RenderView --> Cull
    CasterViews -- CasterViews --> Cull[GpuCulling]
    Above -- AuxiliaryViews --> Cull
    Lod -- MeshLods --> Cull
    Imp -- MeshProxies --> Cull
    Imp -- MeshProxies --> Maps
    Cull -- DrawLists --> Maps[ShadowMaps draw]
    Cull -- DrawLists --> Heights[SkyOcclusion draw]
    Cull -- DrawLists --> Surfaces[DeferredRendering draw]
    Cull -- DrawLists --> ImpDraw[Impostors draw]
    Surfaces -- GBuffer --> ImpDraw
    Surfaces -- GBuffer --> Light[DeferredRendering light]
    Lights -- WorldLights --> Light
    Surfaces -- GBuffer --> Shadowed[ShadowMaps surfaces]
    Maps -- DrawnShadowMaps --> Shadowed
    Shadowed -. Directional and local light visibility images .-> Light
    Surfaces -- GBuffer --> Vol[PostProcessing surfaces]
    Effects -- CameraView --> Vol
    Vol -. Environment visibility and ambient images .-> Light
    Surfaces -- GBuffer --> Gtao[AmbientOcclusion]
    Gtao -. Surface occlusion image .-> Light
    Surfaces -- GBuffer --> Heights
    Heights -. Environment visibility image .-> Light
    Surfaces -- GBuffer --> SsrRays[ScreenSpaceReflections rays]
    SsrRays -. Environment visibility image .-> Light
    Cube -- EnvironmentLight --> Light
    Surfaces -- GBuffer --> Ssr[ScreenSpaceReflections pass]
    SsrRays -- SsrRays --> Ssr
    Surfaces -- GBuffer --> SkyDraw[Sky draw]
    Light -- Picture --> Taa[TemporalAntiAliasing]
    Taa -- Picture --> Post[PostProcessing picture]
    Effects -- CameraView --> Post
    Post -- Picture --> Output[Core output]
```

- The diagram leaves out the `GpuWorld`, which most steps also take.
- The `GBuffer` is the one record of the renderer's images: the targets of the prepass, the lit picture (`Final`),
  the constants of the view and the transparency's layers. A gem that reads or writes one of them takes the
  `GBuffer` and uses its member. The sky, the reflections and the glass draw into `Final`.
- More than one step can make the `Picture`, when each later one also takes it. Each step that takes it gets the
  newest one, in the order of the project's gems. Without TemporalAntiAliasing, PostProcessing takes the picture of the
  lighting, and without PostProcessing the output shows the HDR picture.
- An input with a nullable type is optional. Without the gem that makes it, the step that takes it runs without it.
- A `RenderStage` gives the order of the passes in a frame. Core names the stages of its own passes: prepare, output,
  cover and the overlay, which holds the debug UI and the failure banner. A gem names the stages of its phases between
  them: `CullStage` of GpuCulling has the early culling, the depth pyramid, the late culling, light view setup, light
  views and the next frame's depth pyramid, and `DeferredStage` of DeferredRendering has the early prepass, the late
  prepass, lighting, opaque, background, reflections, transmissive and resolve. Impostors, SkyOcclusion and
  PostProcessing each have one stage of their own. The graph orders the passes by stage, and the passes of one stage in
  the order that they were recorded. A pass that writes a resource comes before each pass that reads it: in an earlier
  stage, or in the same stage when it is recorded first. Each reader declares the read.
- A gem can also share a picture of the view through an image of Core (`ImageKey`), with no record between the steps.
  The steps that write it run before the steps that read it, and a read with no writer gives the key's default.
  The first write sets the image, and each later write multiplies into it. A pass that takes `graph.ReadEarlier`
  reads, with `LoadEarlier` in its shader, what the writes before it left.
  `SurfaceImages.cs` of DeferredRendering keeps the keys of the surfaces' images, each with one layer for the opaque
  surface and one for each transparency layer. A pass that writes them calls `WriteSurfaceLayers` of
  `DeferredRendering/Layers.slang`, which finds the layers of a pixel and calls the pass's `ISurfaceWriter` for each:
  - `EnvironmentVisibility`: the part of the sky's diffuse light, specular light, and light let through. The
    PostProcessing gem and a sky occlusion gem write it, and a reflections gem scales its specular channel by what
    its rays miss. The sky occlusion gem writes in a stage of its own after the others, so it reads their writes in
    any order of the gems. The light reads it.
  - `AmbientLight` and `AmbientFloor`: the ambient light and its floor, which replace the renderer's own by a weight.
    The PostProcessing gem writes them, and the light reads them.
  - `DirectionalVisibility`: the part of the directional light that reaches the surface. A shadow gem writes it, and the
    light reads it.
  - `LocalLightVisibility`: the shadows of the first four shadowed point, spot and rect lights whose range holds the
    surface, a channel for each, in the order of the world's lights (`DeferredRendering/LightVisibility.slang`). A
    shadow gem writes it, and the light reads it.
  - `SurfaceOcclusion`: the bent normal in the world and the visibility of the ambient light. An ambient occlusion gem
    writes it, and the light reads it.
- The settings of a gem are in its `<Gem>Settings` class, under the category of the class. `query` with the category
  lists them, as `query ShadowMaps`, and `set` changes one, as `set ShadowMaps.MaximumDistance 200`. The category of
  the deferred renderer's settings is `Rendering`. The category of Core's view settings is `View`.
- The shaders of a gem are the `Shaders/` modules in its `Resources` folder. They import the shader library
  ([Shaders](SHADERS.md)) and the seams of the renderer, such as `DeferredRendering/LightVisibility.slang`.
- A gem registers the debug views of its own data with Core's `DebugViews`, each as `Owner.Name` with a summary.
  `query DebugViews.All` lists them, and `set DebugViews.Shown <key>` shows one in place of the finished picture
  (`Final`). A step compares `RenderFrame.DebugView` with the `DebugView` that it registered, and does work for its own
  views only while one shows. The renderer gives the target that a view draws into.

### The G-buffer

The `GBuffer` of a view holds these targets. Each has the same name in C#, in Slang and on the GPU.

| Target | Format | Holds |
| --- | --- | --- |
| `Final` | `R16G16B16A16Sfloat` | The lit picture. The lighting writes the light of each surface and its emissive light. The sky and the glass draw into it after that |
| `Normal` | `A2B10G10R10Unorm` | The world normal as `n * 0.5 + 0.5`, and 2 bits of flags: stand-in and porous |
| `Emission` | `R16G16B16A16Sfloat` | The emissive light, with the exposure |
| `Albedo` | `R8G8B8A8Unorm` | The base colour at gamma 2.2, and the perceptual roughness in alpha |
| `Metallic` | `R8G8B8A8Unorm` | The reflectance, the metallic and the occlusion of the material, and the diffuse transmission in alpha |
| `Motion` | `R16G16Sfloat` | The motion in UV since the last frame |
| `Depth` | `D32Sfloat` | The depth, reversed |

The prepass draws `Normal`, `Motion`, `Albedo`, `Metallic`, `Emission` and `Depth`. `Depth` is the target of Core's
view, and the renderer makes the other targets. Each target lives only in the frame.

## The gems

| Gem | What it does | Source |
| --- | --- | --- |
| `DeferredRendering` | The G-buffer of each view, the prepass that draws the opaque and masked surfaces into it, the transparency list and its two layers of glass, the clustered lights and the deferred lighting of those surfaces, and the ambient light | Bevy `bevy_pbr` prepass and deferred, Bevy order-independent transparency |
| `GpuCulling` | Frustum and two-pass occlusion culling on the GPU, and the draw lists of each view and shadow view | Bevy `bevy_pbr` mesh preprocess |
| `LevelsOfDetail` | Levels of detail of each mesh, picked by their error on the screen | meshoptimizer |
| `Impostors` | Octahedral impostors of the meshes that many instances draw, baked on the GPU, in place of an instance small on the screen | Godot-Octahedral-Impostors (MIT) |
| `ShadowMaps` | Cascades of the sun, and maps of point, spot and rect lights | Bevy `bevy_pbr` shadows |
| `AmbientOcclusion` | Ambient occlusion from the depth and the normal | Intel XeGTAO |
| `Sky` | The sky of the sun's direction, behind the world and as a cube, and the diffuse and specular light of the sky cube | Godot `ProceduralSkyMaterial`, Bevy `generate.rs` |
| `ScreenSpaceReflections` | Reflections of what is on the screen, with the sky's light where a ray misses | Bevy SSR |
| `SkyOcclusion` | The part of the sky's light that a point sees, from the world's heights seen from above | Assassin's Creed 4 World Ambient Occlusion (talk), xarray-spatial's sky-view factor, XeGTAO's slice integral |
| `TemporalAntiAliasing` | Anti-aliasing over frames, and upscaling of a picture drawn 1.5 times smaller | Bevy TAA, Filament TAA upscaling |
| `PostProcessing` | The effects of the volumes: the point effects at each surface, the pixel effects on the picture, and auto exposure, bloom and the AgX tonemap | Magic, Bevy |
| `MeshTiles` | Cuts each large mesh of an entity with the tag `static` into tiles on its domain's grid as the domain loads, so that a view draws only the tiles that it sees | Magic |

Each rendering gem has a README in its folder, which tells its passes and settings.

The lights of the world are its point, spot and rect lights, and one directional light. `DeferredRendering` writes a
`GpuLight` row for each point, spot and rect light, in that order (`WorldLights`). It puts each row into the clusters of
a view that the sphere of its range touches, and the shading of a surface reads only the lights of its cluster. A light
gives no light past its range.

A `RectLight` is a rectangle that gives light from one side, the +Z of its entity. Its `Intensity` is in candela, so
its luminance in nits is its intensity over its area. The shading integrates the rectangle with linearly transformed
cosines, as Bevy's `rect_light` does. The diffuse light is Lambert's, and the specular light is the GGX lobe from a
table ([DeferredRendering](../src/Gems/Rendering/DeferredRendering/README.md#lights)). A rect light has no texture.

A rect light casts its shadow from the centre of its rectangle, as a point light does: `ShadowMaps` gives it the cube
of a point light. The soft edge of the shadow is that of a disc with the area of the rectangle. Bevy's rect light has
no shadow, so this shadow is Magic's own and not a port. The light of the whole rectangle gives a shadow that is
softer along the long side of the rectangle. This shadow does not show that
([ShadowMaps](../src/Gems/Rendering/ShadowMaps/README.md#limits)). `IsShadowless` turns the shadow off.

No shadow is pitch black: the deferred renderer has an ambient floor. The indirect diffuse light of a surface is at
least its diffuse colour times the floor, and no occlusion takes the floor away. The floor follows the world's light
(`Rendering.IsAmbientFloorLit`), as the light that bounces does: it is `Rendering.AmbientFloorShare` nits for each lux
that the brightest directional light gives the ground, in the colour of `Rendering.AmbientFloorColor`. So a shadow shows
as a dark shade by day, and the night, which the moon lights a million times less, stays dark. With the switch off, the
floor is one fixed light (`Rendering.AmbientFloor`, 0.2 nits) everywhere, also in the volumes of an ambiance, which the
visual tests use, and which daylight shows as black. The floor lifts only what is darker than it, as the Source engine's
`env_ambient_light` does, so a lit surface does not change. Inside a volume with an `AmbianceEffect` material, the
volume's ambient light and floor take the place of the renderer's, by the volume's weight at each point, so the light of
a room shows from outside it. Its floor follows the world's light too, clamped to the ambiance's own floor and ceiling,
so a room that the sun lights only through its windows keeps a lower floor than the open ground
([PostProcessing](../src/Gems/Rendering/PostProcessing/README.md#point-effects)).

A `PostProcessing` of Core names the effects, each as a material, and where they hold (`PostProcessing.Shape`):
everywhere, or in a volume, which is a box or a sphere that the entity's `Transform` places. The effects of one that
holds everywhere are under each volume.

A pixel effect changes the picture of a view. Its shader implements `IPixelEffect`. The PostProcessing gem blends the
params of the volumes that the camera is in, and mixes the effect into the picture by its weight
at the camera, so the effect fades in as the camera goes into the volume
([PostProcessing](../src/Gems/Rendering/PostProcessing/README.md#pixel-effects)).

A camera effect has params and no code. Its shader implements `ICameraEffect`. The gem that owns it reads the params
as the volumes at the camera blend them. The bloom and the auto exposure take their values this way
([PostProcessing](../src/Gems/Rendering/PostProcessing/README.md#camera-effects)).

A point effect holds at each point of the world inside the volume, so it shows from outside the volume. Its shader
implements `IPointEffect` ([Shaders](SHADERS.md#contracts)). The PostProcessing gem gives each view a row for each
point effect of each volume that it sees (`CameraView.PointEffects`). It blends the params of the volumes at
each pixel, with a blend at the faces of each box, so a camera that walks in through a door sees no pop. The first
point effect is `SkyOcclusionEffect`. It scales the sky's light inside a box. Each roofed room needs one, because the
sky occlusion map takes a roof as thin and lets the sky's light in under it
([PostProcessing](../src/Gems/Rendering/PostProcessing/README.md#point-effects)).

## Materials

A material is a material shader of the shader library's contract and its params ([Shaders](SHADERS.md)): a struct
that implements `IMaterial` and gives `SurfaceOutputs`. The renderer turns the surface into Bevy's `StandardMaterial`
and lights it. The material asset says how the surface mixes with what is behind it, and the renderer draws each
material in one of Bevy's phases:

| Phase | Material | How it draws |
| --- | --- | --- |
| Opaque | `transparency` is `opaque`, or `alphaMode` is `opaque` | In the prepass, which writes the surface. One full-screen pass then lights each pixel |
| Masked | `transparency` is `masked`, or `alphaMode` is `mask` | As opaque, with the pixels under `alphaCutoff` cut out |
| Transmissive | The shader declares `Translucent = 1`, or `transmission.specular` is more than 0 | In the transparency list, after the opaque ones. It refracts a copy of the picture behind it |
| Transparent | `transparency` is `transparent`, or `alphaMode` is `blend`, `premultiplied`, `add` or `multiply` | In the transparency list, after the opaque ones, blended |

- `alphaMode`, `alphaCutoff`, `transmission` and `castsShadows` are optional fields of the material asset. Without
  them, a material draws as its `transparency` says.
- A translucent shader, as `Glass`, lets one less its surface's alpha through, as Bevy's specular transmission.
  `transmission` sets the specular and diffuse transmission, the thickness, the index of refraction and the
  attenuation.
- The diffuse transmission lets the light of the sun, the sky and the ambient light through to the back of a
  surface, as Bevy's does, not that of the point, spot and rect lights. An opaque or masked material keeps its diffuse
  transmission in the G-buffer, so the leaves of the trees take it: 0.25, which lights a tree from below and keeps
  its green from the side. A porous surface that faces away from the sun takes the sun's shadow at its back.
- An opaque or masked material casts shadows. A transmissive or transparent material casts none. Set `castsShadows` in
  the material asset to change this. A renderer with `IsShadowless` casts none.
- The instances of one mesh and one material shader, at one level of detail, draw in one indirect draw, each with its
  own material row.
- The culling keeps the transmissive and transparent instances that are in the frustum and that the depth of this
  frame's early prepass does not hide. They draw at their level of detail, and never as a proxy. Each fragment
  appends its surface to a list for its pixel. The two nearest surfaces of each pixel are its layers, and the
  others are not drawn. Each layer is lit and composed over a copy of the picture behind it, the far one first, so
  that the near glass refracts the far glass. The list keeps 2 rows for each pixel of the view; a fragment past that
  is dropped, and the log tells the count. The debug view `DeferredRendering.LayerCount` shows the layers of each
  pixel: none black, one green, two red.
- A material shader that declares `Porous = 1`, as `Foliage`, lets the sky's light through it: the sky occlusion gem
  fades the sky through it and leaves it out of its map of the solid surfaces. A renderer with any porous material is
  porous whole, so a tree's trunk and branches are porous as its leaves are. Two limits follow:
  - A model whose bark and leaves are two renderers, on two entities, does not join: its bark stays solid.
  - A solid model with one porous material in the same renderer, such as a house with an ivy material, turns porous
    whole, so the sky reaches under its roof. Give the ivy its own renderer.

## Cameras and picture size

- Each camera with a target draws one view. A camera without a target draws into the window.
- `View.Resolution` sets the size of the picture. `View.RenderScale` draws the world smaller when no gem
  asks for a size.
- `View.Ev100` is the exposure of the camera. `PostProcessing` adapts it to the light of the scene.

## Failures

What each failure looks like is in [Debugging](DEBUGGING.md#failures).

- A model that does not load draws as a flashing teal cube of one metre. A failed material, material shader, param or
  texture flashes on the mesh of its entity, solid or in stripes. The text on the mesh reads `<Kind> failed: <what>`,
  as `Model failed: Models/Bench.fbx`. The log gets one error for each failure.
- Each failure of a frame is one line of the banner at the top of the window. `GpuResources` tells a failed ask or
  shader of a step with the name of its gem, as `Shader failed: AmbientOcclusion lacks a shader`. A gem tells a
  failure of its own with `RenderFrame.Fail`, as `Shader failed: A material is not drawn`. The banner shows eight
  lines. The last line counts the rest.
- A post effect that fails is one line of the banner. The other effects run.
- A shader that does not compile leaves out the passes that run it, and logs one error.
- Core's output draws the banner. Its shader is `Embedded/FailureBanner.slang` in Core's assembly, at
  `Shaders/FailureBanner.slang`. To replace it, put a file at that path in the project, with its `.meta`. It imports
  only its font, `Core/Font.slang`, which has each printable ASCII character, 32 to 126. The font is
  `Embedded/Font.slang` in Core's assembly too, at `Shaders/Core/Font.slang`, so the banner builds when no shader
  file is found.
  `set DebugViews.Shown Output.BannerFont` shows one line of all of them.
- A screenshot is taken before the banner, so it shows the picture alone.

## Debug views

The deferred renderer registers the debug views that its shading draws (`DeferredDebugViews.cs`). Core's output
registers the banner's font and the depth. Each registers with Core's `DebugViews`.
`set DebugViews.Shown <key>` shows one in place of the picture, and `Final` shows the finished frame:

| Key | Stage | What it shows |
| --- | --- | --- |
| `DeferredRendering.Albedo` | Data | The base colour |
| `DeferredRendering.Normal` | Data | The normal that lights each surface |
| `DeferredRendering.Roughness` | Data | The perceptual roughness |
| `DeferredRendering.Metalness` | Data | The metalness |
| `DeferredRendering.Occlusion` | Data | The least of the ambient occlusion and the material's |
| `DeferredRendering.IndirectDiffuse` | Light | What a white diffuse surface reflects of the indirect light, in nits |
| `DeferredRendering.Emissive` | Data | The light that each surface gives off |
| `DeferredRendering.Unlit` | Data | The base colour and the light given off, with no other light |
| `DeferredRendering.LightingOnly` | Light | All the light that a white, rough, non-metal surface reflects, in nits |
| `DeferredRendering.LayerCount` | Data | The transparency layers of each pixel: none black, one green, two red |
| `ShadowMaps.Cascades` | Data | The sun's cascade of each surface, a hue for each, as Bevy's cascade view |
| `ShadowMaps.SunVisibility` | Data | The part of the sun's or the moon's light that its map and its contact shadows leave |
| `AmbientOcclusion.Raw` | Data | The visibility that XeGTAO gives each pixel, before the material |
| `AmbientOcclusion.BentNormal` | Data | XeGTAO's bent normal in the world |
| `SkyOcclusion.Visibility` | Data | The part of the sky's diffuse light that reaches each surface, after each gem that writes it: black for none, white for all |
| `ScreenSpaceReflections.Raw` | Light | The light that the screen-space reflections add at their hits, alone |
| `Output.BannerFont` | Light | The picture, with one line of the failure banner's font |
| `Output.Depth` | Data | The distance to the nearest surface, black at `View.DepthViewFar` |
| `DeferredRendering.Motion` | Data | The motion of each pixel |

Each gem registers its own views. A view of an image of `SurfaceImages` is a `SurfaceDebugView` of DeferredRendering,
which extends `DebugView`: the number that the shading draws through the `DebugView` of its constants, so the renderer
draws the view with no knowledge of the gem. The screen-space reflections' pass draws its own view. A Data view shows as
it is, with no temporal gem and no post effect. A Light view goes through the temporal gem and the post effects as the
picture does.

To measure the light against a path tracer, use the reference views ([Debugging](DEBUGGING.md#reference-views)).
`screenshot --hdr` also saves the first view's picture after the temporal gem and before the post effects, in nits,
as a PFM: what the viewer sees, before the exposure and the tonemap.

## Change the renderer

- `Renderer` has one `Render` method for each step. Each method is its step, in order from top to bottom.
- `GpuMeshes`, `GpuTextures` and `GpuMaterials` read an asset when a frame first asks for it. `Instances` keeps a row
  for each mesh of each renderer, and writes again only the rows of what moved. A mesh gets its row only when its
  material and the material's textures are on the GPU, so nothing draws a material without its textures.
- A model, a texture or a material's row that no frame asked for in 600 frames unloads
  (`GpuResources.AssetUnusedFrames`). Ask for an asset in each frame that draws with it. `Instances` asks for the
  models and the materials of its rows, and an ask for a material's row is an ask for its textures.
- The meshes, the levels of detail and the material rows are in pools. An asset that unloads gives its range of the
  pool back, and the next asset takes the first free range that is large enough (`RangeAllocator`). Nothing moves
  an asset that stays. A pool ends earlier when its last range is free, and its buffer then becomes smaller.
- The index of a mesh holds while its model is on the GPU. After the model unloads, a different mesh can get the
  index. Each load has a version (`WorldMesh.Version`, 0 for an index with no mesh). A gem that keeps data by the
  index of a mesh compares the version when `GpuWorld.MeshesVersion` changes, and makes its data again for an index
  whose version is different.
- `GpuMaterials` in Core writes the row of a material from the reflected fields of its shader struct.
- A pass is one `RenderGraph.Compute` or `RenderGraph.Draw` call. The call names what the pass reads and writes.
- The graph puts the passes of a view into batches, and the GPU provider puts in one barrier call before each batch.
  A pass runs as early as its declared uses let it, also before a pass of an earlier stage. So declare each resource
  that a pass reads or writes, also a resource that its shader reads through a heap id in its constants. The graph
  declares the targets of a draw, the index buffer of an indexed draw, and the arguments and counts of an indirect
  draw or dispatch itself. In Debug builds it warns one time about a pass that dispatches or draws but declares no
  write.
- The maker of a constants buffer says one time which resources its rows name (`RenderGraph.Link`). A pass that
  reads the buffer in a shader then reads them too, so a reader declares only the buffer.
- A pass that draws the world's meshes reads `GpuWorld.Constants`. Core linked the world's vertices, instances,
  meshes and materials to it. Declare `GpuWorld.Failures` too when the shader of the pass shows the failures of a
  mesh.
- A pass that draws one batch from a list of `DrawLists` ends with `DrawBatch`, the extension of `DrawPass` in
  GpuCulling, which draws the draws that the culling kept of the batch in that list.
- A draw over the whole target is one triangle at depth 0, with the pixel shader of the step:
  `DrawShaders.CreateFullscreen` makes its shaders, and `DrawPass.DrawTriangle` draws it with no buffers. Change the
  depth mode of its shaders with `with` for a draw that tests the depth, as the sky's draw does.
- A step draws nothing until each shader entry point that it runs is built. `GpuResources.IsReady` tells if they
  are, and tells the frame when one of them failed. A step calls it first, and returns for this frame on false.
- A step asks `GpuResources` with its frame: `GetTexture`, `GetTransientTexture`, `GetBuffer` and `GetSampler` give the
  handle, `GetConstants` gives a buffer with the constants of a pass in it, and `GetRows` a buffer with rows in it. A
  name is the view's own in a step that runs for each view (`RenderFrame.ForAllViews` gives the one that the views
  share). When an ask fails, `GpuResources` tells the frame that the gem lacks a resource; when an upload fails, it
  tells that uploads are dropped. So a step makes its asks, reads `RenderFrame.LacksResource` one time before it records
  its passes, and returns when it is true.
- A step that keeps something from frame to frame keeps the `LastRun` of the work that made it. When
  `LastRun.IsFrameBefore` is false, the work did not run in the frame before, and the step makes the thing again.
- Each frame, a step asks Core's `GpuResources` for its textures, buffers and samplers by name and description. The
  same name and description give the same resource. `GpuResources` makes and destroys each one through the GPU
  provider, and destroys a texture or a buffer that no frame asked for in 3 frames. A frame that leaves out a step
  that threw does not count, so what that step keeps is there when it runs again. A sampler lives until the GPU
  provider shuts down. A resource that each view has of its own takes the view's index. A transient texture
  (`GetTransientTexture`) is the exception: it keeps nothing from the last frame, so the first use of it in each
  frame must write all of it.
- A buffer whose rows come and go takes its description from `BufferDescription.CreateGrowing`. Its size is a power
  of two with a minimum, so that the buffer seldom grows, and a buffer that grows keeps its contents.
- A step uploads through `GpuResources.Upload`, which counts what each resource got (`query resources`).
- A C# struct that a shader reads is the twin of a Slang struct. Change both together
  ([Shader Standards](SHADER_STANDARDS.md)).
