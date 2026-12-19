# Rendering

The rendering gems draw the world into the window. Core keeps the world on the GPU, makes the views, runs the steps
of the gems in order, manages the resources of the GPU, and shows each view. The renderer, `DeferredRendering`, lights
the opaque surfaces of each view in one deferred pass and its glass as two layers over them. The other gems add parts
of the picture: culling, levels of detail, impostors, shadows, ambient occlusion, the sky and its light, the effects
of the volumes, reflections, anti-aliasing, upscaling and the post effects. A project lists the gems that it wants in
its `.magic` file.

Core names no type, shader, stage or failure of a gem. A record, an image key or a shader module is in the gem that
makes it, and a gem that reads it references that gem. One exception: an input that an optional gem fills is in the
gem that reads it, such as `MeshLods` and `EnvironmentLight` in DeferredRendering. A gem that is not
listed leaves its records out, and the steps that take them as optional inputs run without them.

```mermaid
flowchart LR
    CS[CascadedShadows] --> DR[DeferredRendering]
    SM[ShadowMaps] --> DR
    SO[SkyOcclusion] --> DR
    IMP[Impostors] --> DR
    LOD[LevelsOfDetail] --> DR
    AO[AmbientOcclusion] --> DR
    TAA[TemporalAntiAliasing] --> DR
    SKY[Sky] --> DR
    PR[ProbeReflections] --> DR
    PP[PostProcessing] --> DR
```

Each arrow is a reference. Each gem also references Core. A second renderer brings its own records, and the gems
that draw into it reference it.

Core's part is in `src/Core/Graphics/`. Each folder is an area, with the namespace `Magic.Graphics.<Folder>`:

| Folder | Holds |
| --- | --- |
| `Api/` | What a GPU provider gives and gets: `IGraphicsApi`, the handles, the descriptions, the commands of a frame |
| `Resources/` | The resources of the GPU by name, which the render graph gives to the gems, and the meshes, textures and materials of the assets on the GPU |
| `Shaders/` | `IShaderCompiler` and the entries that it compiles |
| `Graph/` | The `RenderGraph` that the steps record their passes into, Core's stages, and the images of a view |
| `Steps/` | The forms of a render step (`IRender`), the frame that a step gets, and the order of the steps |
| `Worlds/` | The world on the GPU: its instances, meshes and batches, the lists of its lights and volumes, and the rows of it that the shaders read |
| `Views/` | The views of the frame: their depth, matrices and rows, and the jitter of a view |
| `Output/` | What shows each view in the window: the `Picture`, the output, the debug views and the failure banner |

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
    World -- GpuWorld --> Probes[ProbeReflections capture]
    Probes -- CaptureViews --> Views
    CoreView -- RenderView --> ProbeList[ProbeReflections probes]
    ProbeList -- ReflectionProbes --> Light
    CoreView -- RenderView --> Cascades[CascadedShadows views]
    Cascades -- CasterViews --> CasterViews[ShadowMaps views]
    CoreView -- RenderView --> CasterViews
    Lights -- WorldLights --> CasterViews
    CoreView -- RenderView --> Above[SkyOcclusion view]
    CoreView -- RenderView --> Cull
    CasterViews -- CasterViews --> Cull[DeferredRendering culling]
    Above -- AuxiliaryViews --> Cull
    Lod -- MeshLods --> Cull
    Imp -- MeshProxies --> Cull
    Imp -- MeshProxies --> Cascades
    Imp -- MeshProxies --> CasterViews
    Cull -- DrawLists --> SunMaps[CascadedShadows draw]
    Cull -- DrawLists --> Maps[ShadowMaps draw]
    Cull -- DrawLists --> Heights[SkyOcclusion draw]
    Cull -- DrawLists --> Surfaces[DeferredRendering draw]
    Cull -- DrawLists --> ImpDraw[Impostors draw]
    Surfaces -- GBuffer --> ImpDraw
    Surfaces -- GBuffer --> Light[DeferredRendering light]
    Lights -- WorldLights --> Light
    Surfaces -- GBuffer --> Sunlit[CascadedShadows surfaces]
    SunMaps -- DrawnCascades --> Sunlit
    Sunlit -. Directional visibility image .-> Light
    Surfaces -- GBuffer --> Shadowed[ShadowMaps surfaces]
    Maps -- DrawnShadowMaps --> Shadowed
    Shadowed -. Local light visibility image .-> Light
    Surfaces -- GBuffer --> Vol[PostProcessing surfaces]
    Effects -- CameraView --> Vol
    Vol -. Environment visibility and ambient images .-> Light
    Surfaces -- GBuffer --> Cacao[AmbientOcclusion]
    Cacao -. Surface occlusion image .-> Light
    Surfaces -- GBuffer --> Heights
    Heights -. Environment visibility image .-> Light
    Cube -- EnvironmentLight --> Light
    Surfaces -- GBuffer --> SkyDraw[Sky draw]
    Light -- Picture --> Taa[TemporalAntiAliasing]
    Taa -- Picture --> Post[PostProcessing picture]
    Effects -- CameraView --> Post
    Post -- Picture --> Output[Core output]
```

- The diagram leaves out the `GpuWorld`, which most steps also take.
- The `GBuffer` is the one record of the renderer's images: the targets of the prepass, the lit picture (`Final`),
  the constants of the view and the transparency's layers. A gem that reads or writes one of them takes the
  `GBuffer` and uses its member. The sky and the glass draw into `Final`.
- More than one step can make the `Picture`, when each later one also takes it. Each step that takes it gets the
  newest one, in the order of the project's gems. Without TemporalAntiAliasing, PostProcessing takes the picture of the
  lighting, and without PostProcessing the output shows the HDR picture.
- The `CasterViews` are made in the same way. CascadedShadows makes the first views, the cascades of the sun, and
  ShadowMaps adds the views of the point, spot and rect lights after them. The culling gets the newest. Each gem works
  without the other.
- An input with a nullable type is optional. Without the gem that makes it, the step that takes it runs without it.
- A gem that gives `CaptureViews` asks Core for capture views: views at a place, a turn and a size that the gem
  picks, after the camera's views. `RenderView.CaptureOf` names the camera's view whose light, and whose shadow
  maps of the point, spot and rect lights, a capture view uses. A capture view fits its own cascade of the sun. A
  step that needs a camera, such as TemporalAntiAliasing, the SkyOcclusion map and PostProcessing, does nothing for a
  capture view.
- A `RenderStage` gives the order of the passes in a frame. Core names the stages of its own passes: prepare, output,
  cover and the overlay, which holds the debug UI and the failure banner. A gem names the stages of its phases between
  them, as `CullStage` and `DeferredStage` of DeferredRendering. The graph orders the passes by stage,
  and the passes of one stage in the order that they were recorded. A pass that writes a resource comes before each
  pass that reads it: in an earlier stage, or in the same stage when it is recorded first. Each reader declares the
  read.
- A gem can also share a picture of the view through an image of Core (`ImageKey`), with no record between the steps.
  The steps that write it run before the steps that read it, and a read with no writer gives the key's default.
  The first write sets the image, and each later write multiplies into it. A pass that takes `graph.ReadEarlier`
  reads, with `LoadEarlier` in its shader, what the writes before it left.
  `SurfaceImages.cs` of DeferredRendering keeps the keys of the surfaces' images, each with one layer for the opaque
  surface and one for each transparency layer. A pass that writes them calls `WriteSurfaceLayers` of
  `DeferredRendering/Layers.slang`, which finds the layers of a pixel and calls the pass's `ISurfaceWriter` for each:
  - `EnvironmentVisibility`: the part of the sky's diffuse light, specular light, and light let through. The
    PostProcessing gem and a sky occlusion gem write it. The sky occlusion gem writes in a stage of its own after the
    others, so it reads their writes in any order of the gems. The light reads it.
  - `AmbientLight` and `AmbientFloor`: the ambient light and its floor where an `Ambiance` of a volume holds, which
    replace the world's by a weight. The PostProcessing gem writes them, and the light reads them.
  - `DirectionalVisibility`: the part of the directional light that reaches the surface. A shadow gem writes it, and the
    light reads it.
  - `LocalLightVisibility`: the shadows of the first four shadowed point, spot and rect lights whose range holds the
    surface, a channel for each, in the order of the world's lights (`DeferredRendering/LightVisibility.slang`). A
    shadow gem writes it, and the light reads it.
  - `SurfaceOcclusion`: the visibility of the ambient light, and the direction in the world that this light comes
    along. An ambient occlusion gem writes it, and the light reads it.
- The settings of a gem are in its `<Gem>Settings` class, under the category of the class. `query` with the category
  lists them, as `query CascadedShadows`, and `set` changes one, as `set CascadedShadows.MaximumDistance 200`. The
  category of the deferred renderer's settings is `Rendering`. The category of Core's view settings is `View`.
- The shaders of a gem are the `Shaders/` modules in its `Resources` folder. They import the shader library
  ([Shaders](SHADERS.md)) and the seams of the renderer, such as `DeferredRendering/LightVisibility.slang`.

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
| `DeferredRendering` | Frustum and two-pass occlusion culling on the GPU, and the draw lists of each view and shadow view. The G-buffer of each view, the prepass that draws the opaque and masked surfaces into it, the transparency list and its two layers of glass, the clustered lights and the deferred lighting of those surfaces, and the ambient light | Bevy `bevy_pbr` mesh preprocess, prepass and deferred, Bevy order-independent transparency |
| `LevelsOfDetail` | Levels of detail of each mesh, picked by their error on the screen | meshoptimizer |
| `Impostors` | Octahedral impostors of the meshes that many instances draw, baked on the GPU, in place of an instance small on the screen | Godot-Octahedral-Impostors (MIT) |
| `CascadedShadows` | The shadow of the sun and the moon: cascades that the GPU fits to the depth of each frame, and a screen-space shadow | Bevy `bevy_pbr` shadows, MJP's Shadows (SDSM), Bend Studio's screen-space shadows |
| `ShadowMaps` | Maps of point, spot and rect lights | Bevy `bevy_pbr` shadows |
| `AmbientOcclusion` | Ambient occlusion from the depth and the normal | AMD FidelityFX CACAO |
| `Sky` | The sky of the sun's direction, behind the world and as a cube, and the diffuse and specular light of the sky cube | Godot `ProceduralSkyMaterial`, Bevy `generate.rs` |
| `SkyOcclusion` | The part of the sky's light that a point sees, from the world's heights seen from above | Assassin's Creed 4 World Ambient Occlusion (talk), xarray-spatial's sky-view factor, XeGTAO's slice integral |
| `ProbeReflections` | Reflection probes: the cubes of each `Reflection`, whose specular light the smooth surfaces within its radius that it sees take in place of the room light fill | Magic |
| `TemporalAntiAliasing` | Anti-aliasing over frames, and upscaling of a picture that the views draw smaller | Bevy TAA, Filament TAA upscaling |
| `PostProcessing` | The effects of the volumes: the point effects at each surface, the pixel effects on the picture, and auto exposure, bloom and the AgX tonemap | Magic, Bevy |

The summary of each gem's `Renderer` tells its passes, and `query <category>` lists its settings. The form of a file
that is a port of a source is in [Shader Standards](SHADER_STANDARDS.md).

The lights of the world are its point, spot and rect lights, and one directional light. `DeferredRendering` writes a
`GpuLight` row for each point, spot and rect light, in that order (`WorldLights`). It puts each row into the clusters of
a view that the sphere of its range touches, and the shading of a surface reads only the lights of its cluster. A light
gives no light past its range.

A `RectLight` is a rectangle that gives light from one side, the +Z of its entity. Its `Intensity` is in candela, so
its luminance in nits is its intensity over its area. Its shadow is Magic's own and not a port: `ShadowMaps` casts it
from the centre of the rectangle, as the shadow of a point light. `IsShadowless` turns the shadow off.

No open shadow is pitch black: the deferred renderer has an ambient floor. The indirect diffuse light of a surface is
at least its diffuse colour times the floor. The ambient occlusion darkens the floor, so corners and contacts show in a
room that no sky lights. The sky occlusion does not change it. The floor lifts only what is darker than it, so a lit
surface does not change.

The ambient light and the floor come from Core's `Ambiance` components, which are data of the domain:

- The `Ambiance` with no `Volume` is the world's. It holds everywhere, and the deferred renderer applies it. A world
  with none has no ambient light and no floor.
- Its `Share` makes the floor follow the light that the brightest directional light gives the ground. A shadow thus
  shows as a dark shade by day, and the night stays dark. A `Share` of 0 gives a fixed floor. The visual tests set
  each ambiance to a fixed floor.
- Where an `Ambiance` with a `Volume` holds, its values take the place of the world's, by the weight of the volume at
  each point. The PostProcessing gem writes the result into `AmbientLight` and `AmbientFloor`.

A `PostProcessing` of Core names the effects, each as a material. They hold in the `Volume` of the entity, which is a
box or a sphere that the entity's `Transform` places, or everywhere when the entity has no `Volume`. The effects of one
that holds everywhere are under each volume. The contract that the shader of an effect implements gives its kind
([Shaders](SHADERS.md#contracts)). The gem blends each kind
as follows:

- A pixel effect (`IPixelEffect`) changes the picture of a view. It fades in as the camera goes into the volume.
- A camera effect (`ICameraEffect`) has params and no code. The gem that owns it reads the params as the volumes at
  the camera blend them (`CameraView.CameraEffects.TryGet`). The bloom and the auto exposure take their values this
  way.
- A point effect (`IPointEffect`) holds at each point of the world inside the volume, so it shows from outside the
  volume. The gem gives each view a row for each point effect of each volume that it sees
  (`CameraView.PointEffects`).
- Each roofed room needs a volume with the point effect `SkyOcclusionEffect`. The sky occlusion map takes a roof as
  thin, and lets the sky's light in under it. Place each box of the effect by these rules:
  - A face that ends in a wall is at least `BlendDistance` past the inner face of the wall, and in front of its outer
    face.
  - Two boxes that meet overlap by at least `BlendDistance`. Two half weights at one point leave a quarter of the
    sky's light.
  - No face comes out through a roof or a wall. Else the outside loses the sky's light.

### Reflections

A Core `Reflection` is a reflection probe at its entity's place. It does not use a `Volume`. Put it in the middle of a
room, or near the reflective surfaces that need it.

- The ProbeReflections gem draws two cubes from the probe's place: the light, and the distance to the nearest surface
  of each texel.
- A surface within the probe's `Radius` takes the probe's specular light where the probe sees it: the distance cube is
  its shadow map, so the light stops at walls. It fades over the last `Blend` metres of the radius.
- One read of the distance cube along the reflection places it, so a smooth surface shows the walls in their place.
- A probe gives no diffuse light. It does not light the surfaces round it.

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
  transmission in the G-buffer, so the leaves of the trees take it. A porous surface that faces away from the sun
  takes the sun's shadow at its back.
- An opaque or masked material casts shadows. A transmissive or transparent material casts none. Set `castsShadows` in
  the material asset to change this. A renderer with `IsShadowless` casts none.
- A model that casts shadows is closed where light must not pass: no hole, and no gap at a seam between two parts. A
  caster that must keep the sun off a surface just behind it is thicker than the sun's biases: 2 cm along the light,
  and 1.8 times the square root of 2 texels of the cascade along the surface's normal.
- The instances of one mesh and one material shader, at one level of detail, draw in one indirect draw, each with its
  own material row.
- The culling keeps the transmissive and transparent instances that are in the frustum and that the depth of this
  frame's early prepass does not hide. They draw at their level of detail, and never as a proxy. Each fragment
  appends its surface to a list for its pixel. The two nearest surfaces of each pixel are its layers, and the
  others are not drawn. Each layer is lit and composed over a copy of the picture behind it, the far one first, so
  that the near glass refracts the far glass. A fragment that finds the list full is dropped, and the log tells the
  count.
- A material shader that declares `Porous = 1`, as `Foliage`, lets the sky's light through it: the sky occlusion gem
  fades the sky through it and leaves it out of its map of the solid surfaces. A renderer with any porous material is
  porous whole, so a tree's trunk and branches are porous as its leaves are. Core bakes the occlusion of each vertex
  of a porous mesh, with its material's holes ([Vertex occlusion](#vertex-occlusion)). Two limits follow:
  - A model whose bark and leaves are two renderers, on two entities, does not join: its bark stays solid.
  - A solid model with one porous material in the same renderer, such as a house with an ivy material, turns porous
    whole, so the sky reaches under its roof. Give the ivy its own renderer.

### Vertex occlusion

Core's world step bakes the occlusion of each vertex of a porous mesh, such as a tree's crown, into the vertex in the
world's pool (`Vertex.Occlusion`, `OcclusionBaker`, `Shading/Occlusion.slang`). Each leaf lights with its own
normal, and the occlusion darkens a leaf deep in the crown. It is a port of the ambient occlusion bake of
[BNAO](https://github.com/Fewes/BNAO) (Felix Westin, MIT):

1. A mesh gets occlusion when its first instance is porous (`InstanceBits.Porous`) and its material is opaque or
   masked. The count of its instances does not matter.
2. The mesh is drawn into a depth atlas of 256 orthographic views, from directions spread evenly over the sphere
   (BNAO's `PointsOnSphere`). A masked material's holes stay empty, so the gaps between needles let the sky through.
3. A compute pass counts, for each vertex, the directions of the half sphere around its normal in which no surface
   is in front of it, and writes the occlusion into the vertex. A gem's extra vertices (`IExtraGeometry`) get their
   own.

The bake runs one mesh a frame, in `RenderStage.Prepare`, when the mesh comes into the pool. A mesh that loads again
into its index is baked again. Until its bake, a mesh draws with no occlusion. `GpuWorld.IsOcclusionPending` tells a
gem that bakes something of a mesh from its vertices, as the Impostors gem does, to wait. The occlusion counts all of
the mesh, not only the leaves near the vertex, so a leaf deep in a crown is dark. Only the mesh's own surfaces hide the
sky: a tree's leaves do not darken its trunk, which is another mesh. A mesh that two materials draw bakes with the
material of its first instance.

## Cameras and picture size

- Each camera with a target draws one view. A camera without a target draws into the window.
- `View.Resolution` sets the size of the picture. `View.RenderScale` draws the world smaller when no gem
  asks for a size.
- `View.Exposure` is the exposure of the camera. `PostProcessing` adapts it to the light of the scene.

## Failures

What each failure looks like, and how a gem reports one, are in [Debugging](DEBUGGING.md#failures).

- Each failure of a frame is one line of the banner at the top of the window. The banner has a fixed number of
  lines (`MaxLines` in `FailureBanner.cs`), and its last line counts the failures that do not fit.
- A post effect that fails is one line of the banner. The other effects run.
- A shader that does not compile leaves out the passes that run it, and logs one error.
- Core's output draws the banner. Its shader is in Core's assembly. To replace it, put a file at
  `Shaders/FailureBanner.slang` in the project, with its `.meta`.
- A screenshot is taken before the banner, so it shows the picture alone.

## Debug views

Each gem registers the debug views of its own data with Core's `DebugViews`, each as `Owner.Name` with a summary. The
deferred renderer registers the views that its shading draws (`DeferredDebugViews.cs`), and Core's output registers
the depth. `query DebugViews.All` lists the views. `set DebugViews.Shown <key>` shows one in place of the picture,
and `Final` shows the finished frame. While a view shows, the debug UI names it in a line on screen:

| Key | Stage | What it shows |
| --- | --- | --- |
| `DeferredRendering.Albedo` | Data | The base colour |
| `DeferredRendering.Normal` | Data | The normal that lights each surface |
| `DeferredRendering.Roughness` | Data | The perceptual roughness |
| `DeferredRendering.Metalness` | Data | The metalness |
| `DeferredRendering.Occlusion` | Data | The least of the ambient occlusion and the material's |
| `DeferredRendering.IndirectDiffuse` | Light | What a white diffuse surface reflects of the indirect light, in nits |
| `DeferredRendering.Emissive` | Data | The light that each surface gives off |
| `DeferredRendering.LightingOnly` | Light | All the light that a white, rough, non-metal surface reflects, in nits |
| `DeferredRendering.LayerCount` | Data | The transparency layers of each pixel: none black, one green, two red |
| `CascadedShadows.Cascades` | Data | The sun's cascade of each surface, a hue for each, as Bevy's cascade view |
| `CascadedShadows.SunVisibility` | Data | The part of the sun's or the moon's light that its map leaves |
| `AmbientOcclusion.Raw` | Data | The visibility that CACAO gives each pixel, before the material |
| `SkyOcclusion.Visibility` | Data | The part of the sky's diffuse light that reaches each surface, after each gem that writes it: black for none, white for all |
| `Output.Depth` | Data | The distance to the nearest surface, black at 100 m |
| `DeferredRendering.Motion` | Data | The motion of each pixel |

- A step compares `RenderFrame.DebugView` with the `DebugView` that it registered, and does work for its own views
  only while one shows. The renderer gives the target that a view draws into.
- A view of an image of `SurfaceImages` is a `SurfaceDebugView` of DeferredRendering, which extends `DebugView`. The
  shading draws it by the number in its constants, so the renderer draws the view with no knowledge of the gem.
- A Data view shows as it is, with no temporal gem and no post effect. A Light view goes through the temporal gem
  and the post effects as the picture does.

To measure the light against a path tracer, use the reference views ([Debugging](DEBUGGING.md#reference-views)).
`screenshot --hdr` also saves the window after the temporal gem and before the post effects, in nits, as a PFM: what
the viewer sees, before the exposure and the tonemap, with each camera in its part of the window.

## Change the renderer

- `Renderer` has one `Render` method for each step. Each method is its step, in order from top to bottom.
- `GpuMeshes`, `GpuTextures` and `GpuMaterials` read an asset when a frame first asks for it. `Instances` keeps a row
  for each mesh of each renderer, and writes again only the rows of what moved. A mesh gets its row only when its
  material and the material's textures are on the GPU, so nothing draws a material without its textures.
- A renderer whose model changes draws its model before until the new model is on the GPU, so a swap of models, such
  as a swap of a model that a gem sets, shows no hole. A renderer that never drew draws nothing until its model
  is on the GPU.
- A model, a texture or a material's row that no frame asked for in 10 seconds unloads. After a `flush`, each one
  that the frame before did not ask for unloads. Ask for an asset in each frame that draws with it. `Instances` asks
  for the models and the materials of its rows, and an ask for a material's row is an ask for its textures.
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
  DeferredRendering, which draws the draws that the culling kept of the batch in that list.
- A draw over the whole target is one triangle at depth 0, with the pixel shader of the step:
  `DrawShaders.CreateFullscreen` makes its shaders, and `DrawPass.DrawTriangle` draws it with no buffers. Change the
  depth mode of its shaders with `with` for a draw that tests the depth, as the sky's draw does.
- A gem works only through the render graph, which its step gets with the frame. Core owns each resource of the GPU:
  no gem holds a texture, a buffer or a sampler from frame to frame.
- A step draws nothing until each shader entry point that it runs is built. `RenderGraph.IsReady` tells if they
  are, and tells the frame when one of them failed. A step calls it first, and returns for this frame on false.
- A step asks the render graph with its frame: `GetTexture`, `GetBuffer` and `GetSampler` give the handle,
  `GetConstants` gives a buffer with the constants of a pass in it, and `GetRows` a buffer with rows in it. A name
  is the view's own in a step that runs for each view (`RenderFrame.ForAllViews` gives the one that the views
  share). A step makes its asks, reads `RenderFrame.LacksResource` one time before it records its passes, and
  returns when it is true. The render graph reports the failed ask
  ([Report a failure from a gem](DEBUGGING.md#report-a-failure-from-a-gem)).
- A step says how long a resource lives when it asks the render graph for it. It keeps no record of the frames in
  which it ran, and no handle from frame to frame:
  - `RenderGraph.GetTexture` gives a texture of this frame. It keeps nothing from the frame before, so the first
    use of it in each frame must write all of it.
  - `RenderGraph.GetPrevious` gives what the frame before wrote under the same name, or none. A step that reads a
    history asks for the two with one description, reads the previous one and writes the one of this frame.
  - `RenderGraph.GetKept` gives a texture or a buffer that stays, and tells if it is stale. The step fills it in each
    frame that gives it as stale. It is stale when it is new, and when the value that the step gave as `madeFrom`
    changed.
- Core knows which passes of a frame ran. A frame that left out a pass that writes a resource, such as a pass whose
  shader builds, gives no previous texture in the next frame and leaves a kept resource stale.
- A flush makes each previous texture none and each kept resource stale: the console command `flush`, and a
  replaced world. A kept resource that an upload filled last is not stale after a flush.
- The index of a view can move to another camera, when a camera before it comes or goes. Core then flushes what it
  keeps for that view alone. What the views share stays.
- Each frame, a step asks for its textures, buffers and samplers by name and description. The same name and
  description give the same buffer, kept resource or sampler. Core makes and destroys each one through the GPU
  provider, and destroys a texture or a buffer that no frame asked for in a few frames. A frame that leaves out a
  step that threw does not count, so what that step keeps is there when it runs again. A sampler lives until the
  GPU provider shuts down. A resource that each view has of its own takes the view's index.
- A buffer whose rows come and go takes its description from `BufferDescription.CreateGrowing`. Its size is a power
  of two with a minimum, so that the buffer seldom grows, and a buffer that grows keeps its contents.
- A step uploads through `RenderGraph.Upload`, which counts what each resource got (`query resources`).
- A C# struct that a shader reads is the twin of a Slang struct. Change both together
  ([Shader Standards](SHADER_STANDARDS.md)).
