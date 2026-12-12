# Rendering

The rendering gems draw the world into the window. Core keeps the world on the GPU, makes the views, applies the
camera effects of the volumes, and shows each view. The renderer, `DeferredRendering`, lights the opaque surfaces of
each view in one deferred pass and its glass as two layers over them. The other gems add parts of the picture:
culling, levels of detail, impostors, shadows, ambient occlusion, the sky, the light of the sky, reflections, anti-aliasing,
upscaling and the post effects. A project lists the gems that it wants in its `.magic` file.

No gem knows another gem. Each one takes records and images that Core defines (`src/Core/Graphics/RenderRecords.cs`,
`SurfaceImages.cs`) and the shader modules of Core's `Shading/` folder, and gives its own records back. A gem that is
not listed leaves its records out, and the steps that take them run without them.

Each feature is a port of a named source with a permissive licence. The source, its version and its licence are in
the first comment of each shader, and in the `THIRD-PARTY-NOTICES.md` of each gem. A change from the source is in a
"Changes from the source" list in that comment.

## Steps

Each gem has a `Renderer` with one or more render steps. Core runs a step after the steps that make its inputs. A
step that takes `RenderViews`, or the output of such a step, runs one time for each view of the frame. Core's view
step makes each view's `RenderView`: its targets, its row and its matrices, and Core's camera effects step makes its
`CameraView`. `DeferredRendering` adds the G-buffer, the `GBuffer`, draws the prepass and the transparency list into
it, lights it, lights the glass's layers over the lit picture, and gives the `LitPicture`. Core's output picks what
each view shows: the picture for the display, the picture after a temporal gem, the lit picture, or a debug view.

```mermaid
flowchart LR
    Scene[Core scene] -- GpuScene --> Views[Core views]
    Views -- RenderViews --> CoreView[Core view]
    Jitter[TemporalAntiAliasing jitter] -- TemporalJitter --> CoreView
    CoreView -- RenderView --> Effects[Core camera effects]
    CoreView -- RenderView --> GBuffer[DeferredRendering view]
    Scene -- GpuScene --> Lod[LevelsOfDetail]
    Scene -- GpuScene --> Imp[Impostors]
    Scene -- GpuScene --> Cube[Sky cube]
    Cube -- EnvironmentCube --> SkyLight[SkyLight]
    CoreView -- RenderView --> CasterViews[ShadowMaps views]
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
    Surfaces -- DrawnSurfaces --> ImpDraw
    Surfaces -- DrawnSurfaces --> Light[DeferredRendering light]
    Surfaces -- DrawnSurfaces --> Shadowed[ShadowMaps surfaces]
    Maps -- DrawnShadowMaps --> Shadowed
    Shadowed -. Sun visibility and local shadow images .-> Light
    Surfaces -- DrawnSurfaces --> Vol[Volumes view]
    Vol -. Sky visibility and ambient images .-> Light
    Surfaces -- DrawnSurfaces --> Gtao[AmbientOcclusion]
    Gtao -. Surface occlusion image .-> Light
    Surfaces -- DrawnSurfaces --> Heights
    Heights -. Sky visibility image .-> Light
    Surfaces -- DrawnSurfaces --> SsrRays[ScreenSpaceReflections rays]
    SsrRays -. Sky visibility image .-> Light
    SkyLight -- EnvironmentLight --> Light
    Light -- LitPicture --> Ssr[ScreenSpaceReflections pass]
    SsrRays -- SsrRays --> Ssr
    Light -- LitPicture --> Taa[TemporalAntiAliasing]
    Light -- LitPicture --> Post[PostEffects]
    Effects -- CameraView --> Post
    Taa -- ResolvedPicture --> Post
    Light -- LitPicture --> Output[Core output]
    Taa -- ResolvedPicture --> Output
    Post -- DisplayPicture --> Output
    CoreView -- RenderView --> SkyDraw[Sky draw]
```

- An input with a nullable type is optional. Without the gem that makes it, the step that takes it runs without it.
- Core's `RenderStage` gives the order of the passes in a frame: prepare, the draws' preparation, culling, prepass,
  light view setup, light views, lighting, opaque, background, reflections, transmissive, resolve, post effects,
  output, cover and the overlay of the failure banner. The graph orders the
  passes by stage, and the passes of one stage in the order that they were recorded. A pass that writes a resource
  comes before each pass that reads it: in an earlier stage, or in the same stage when it is recorded first. Each
  reader declares the read.
- A gem can also share a picture of the view through an image of Core (`ImageKey`), with no record between the steps.
  The steps that write it run before the steps that read it, and a read with no writer gives the key's default.
  The first write sets the image, and each later write multiplies into it. A pass that takes `graph.ReadEarlier`
  reads, with `LoadEarlier` in its shader, what the writes before it left.
  Core's `SurfaceImages.cs` keeps the keys of the surfaces' images, each with one layer for the opaque
  surface and one for each transparency layer:
  - `EnvironmentVisibility`: the part of the sky's diffuse light, specular light, and light let through. The Volumes gem and a
    sky occlusion gem write it, and a reflections gem scales its specular channel by what its rays miss. The light
    reads it.
  - `AmbientLight` and `AmbientFloor`: the ambient light and its floor, which replace the renderer's own by a weight.
    The Volumes gem writes them, and the light reads them.
  - `DirectionalVisibility`: the part of the directional light that reaches the surface. A shadow gem writes it, and the light
    reads it.
  - `LocalLightVisibility`: the shadows of the first four shadowed point and spot lights whose range holds the surface, a
    channel for each, in the order of the scene's lights (`Shading/LightVisibility.slang`). A shadow gem writes
    it, and the light reads it.
  - `SurfaceOcclusion`: the bent normal in the world and the visibility of the ambient light. An ambient occlusion gem
    writes it, and the light and the reflections read it.
- The settings of a gem are in its `<Gem>Settings` class. `query Rendering` lists them, and `set` changes them, as
  `set View.DepthViewFar 50`.
- The shaders of a gem are the `Shaders/` modules in its `Resources` folder. They import the shader library
  ([Shaders](SHADERS.md)) and the seams of the renderer, such as `Shading/LightVisibility.slang`.
- A gem registers the debug views of its own data with Core's `DebugViews`, each as `Owner.Name` with a summary.
  `query DebugViews.All` lists them, and `set DebugViews.Shown <key>` shows one in place of the finished picture
  (`Final`). A step compares `RenderFrame.DebugView` with the `DebugView` that it registered, and does work for its own
  views only while one shows. The renderer gives the target that a view draws into.

## The gems

| Gem | What it does | Source |
| --- | --- | --- |
| `DeferredRendering` | The G-buffer of each view, the prepass that draws the opaque and masked surfaces into it, the transparency list and its two layers of glass, the clustered lights and the deferred lighting of those surfaces, and the ambient light | Bevy `bevy_pbr` prepass and deferred, Bevy order-independent transparency |
| `Volumes` | The point effects of the volumes at each surface | Magic |
| `GpuCulling` | Frustum and two-pass occlusion culling on the GPU, and the draw lists of each view and shadow view | Bevy `bevy_pbr` mesh preprocess |
| `LevelsOfDetail` | Levels of detail of each mesh, picked by their error on the screen | meshoptimizer |
| `Impostors` | Octahedral impostors of the meshes that many instances draw, baked on the GPU, in place of an instance small on the screen | Godot-Octahedral-Impostors (MIT) |
| `ShadowMaps` | Cascades of the sun, and maps of point and spot lights | Bevy `bevy_pbr` shadows |
| `AmbientOcclusion` | Ambient occlusion from the depth and normals | Intel XeGTAO |
| `Sky` | The sky of the sun's direction, as a cube and behind the world | Godot `ProceduralSkyMaterial` |
| `SkyLight` | The diffuse and specular light of the sky cube | Bevy `generate.rs` |
| `ScreenSpaceReflections` | Reflections of what is on the screen, with the sky's light where a ray misses | Bevy SSR |
| `SkyOcclusion` | The part of the sky's light that a point sees, from the scene's heights seen from above | Assassin's Creed 4 World Ambient Occlusion (talk), xarray-spatial's sky-view factor, XeGTAO's slice integral |
| `TemporalAntiAliasing` | Anti-aliasing over frames, and upscaling of a picture drawn 1.5 times smaller | Bevy TAA, Filament TAA upscaling |
| `PostEffects` | Auto exposure, bloom and the AgX tonemap | Bevy |

The README of each gem tells its passes and settings.

No shadow is pitch black: the deferred renderer has an ambient floor. The indirect diffuse light of a surface is at
least its diffuse colour times the floor, and no occlusion takes the floor away. The floor follows the world's
light (`Rendering.IsAmbientFloorLit`), as the light that bounces does: it is `Rendering.AmbientFloorShare` nits for
each lux that the brightest directional light gives the ground, in the colour of `Rendering.AmbientFloorColor`. So a
shadow shows as a dark shade by day, and the night, which the moon lights a million times less, stays dark. With the
switch off, the floor is one fixed light (`Rendering.AmbientFloor`, 0.2 nits) everywhere, also in the volumes of an
ambiance, which the visual tests use, and which daylight shows as black. The floor lifts
only what is darker than it, as the Source engine's `env_ambient_light` does, so a lit surface does not change.
Inside a volume with an `AmbianceEffect` material, the volume's ambient light and floor take the place of the
renderer's, by the volume's weight at each point, so the light of a room shows from outside it. Its floor follows the
world's light too, clamped to the ambiance's own floor and ceiling, so a room that the sun lights only through its
windows keeps a lower floor than the open ground ([Volumes](../src/Gems/Rendering/Volumes/README.md#point-effects)).

A `Volume` of Core is a shape that changes what holds inside it: a box, a sphere, or the convex shape of a model
(`Volume.Shape`). A `PostProcessing` on the same entity names the effects, each as a material. A `PostProcessing` with no `Volume` holds everywhere, under each volume.

A pixel effect changes the picture of a view. Its shader implements `IPixelEffect`. Core blends the
params of the volumes that the camera is in, and the post effects gem mixes the effect into the picture by its weight
at the camera, so the effect fades in as the camera goes into the volume
([PostEffects](../src/Gems/Rendering/PostEffects/README.md#pixel-effects)).

A camera effect has params and no code. Its shader implements `ICameraEffect`. The gem that owns it reads the params
as the volumes at the camera blend them. The bloom and the auto exposure take their values this way
([PostEffects](../src/Gems/Rendering/PostEffects/README.md#camera-effects)).

A point effect holds at each point of the world inside the volume, so it shows from outside the volume. Its shader
implements `IPointEffect` ([Shaders](SHADERS.md#contracts)). The Volumes gem blends the params of the volumes at
each pixel, with a blend at the faces of each box, so a camera that walks in through a door sees no pop. The first
point effect is `SkyOcclusionEffect`. It scales the sky's light inside a box. Each roofed room needs one, because the
sky occlusion map takes a roof as thin and lets the sky's light in under it ([Volumes](../src/Gems/Rendering/Volumes/README.md#point-effects)).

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
  surface, as Bevy's does, not that of the point and spot lights. An opaque or masked material keeps its diffuse
  transmission in the G-buffer, so the leaves of the trees take it: 0.25, which lights a tree from below and keeps
  its green from the side. A porous surface that faces away from the sun takes the sun's shadow at its back.
- An opaque or masked material casts shadows. A transmissive or transparent material casts none. Set `castsShadows` in
  the material asset to change this. A renderer with `IsShadowless` casts none.
- The instances of one mesh and one material shader draw in one indirect draw, each with its own material row.
- The transmissive and transparent instances draw with the full mesh, and the culling does not cull them. Each
  fragment appends its surface to a list for its pixel. The two nearest surfaces of each pixel are its layers, and the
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
- `View.Ev100` is the exposure of the camera. `PostEffects` adapts it to the light of the scene.

## Failures

The failures draw as they did in the deferred renderer ([Debugging](DEBUGGING.md)).

- A model that does not load draws as a flashing teal cube of one metre. A failed material, material shader, param or
  texture flashes on the mesh of its entity, solid or in stripes. The text on the mesh reads `<Kind> failed: <what>`,
  as `Model failed: Models/Bench.fbx`. The log gets one error for each failure.
- Each failure that a gem or Core gives to `RenderFrame.Fail` in a frame is one line of the banner at the top of the
  window, as `Shader failed: Ambient occlusion is not drawn`. The banner shows eight lines. The last line counts the
  rest.
- A post effect that fails flashes a blue frame round the window, with its line along the bottom. The other effects
  run.
- A shader that does not compile leaves out the passes that run it, and logs one error.
- Core's output draws the banner. Its shader is `Embedded/FailureBanner.slang` in Core's assembly, at
  `Shaders/FailureBanner.slang`. To replace it, put a file at that path in the project, with its `.meta`. Its font has
  each printable ASCII character, 32 to 126. `set DebugViews.Shown Output.BannerFont` shows one line of all of them.
- A screenshot is taken before the banner, so it shows the picture alone.

## Debug views

The deferred renderer registers the debug views that its shading draws (`DeferredDebugViews.cs`), and Core's output
registers the depth and the motion, with Core's `DebugViews`.
`set DebugViews.Shown <key>` shows one in place of the picture; `Final` shows the finished frame:

| Key | Stage | What it shows |
| --- | --- | --- |
| `DeferredRendering.Albedo` | Data | The base colour |
| `DeferredRendering.Normal` | Data | The normal that lights each surface |
| `DeferredRendering.Roughness` | Data | The perceptual roughness |
| `DeferredRendering.Metalness` | Data | The metalness |
| `DeferredRendering.Occlusion` | Data | The least of the ambient occlusion and the material's |
| `DeferredRendering.Emissive` | Data | The light that each surface gives off |
| `DeferredRendering.Unlit` | Data | The base colour and the light given off, with no other light |
| `DeferredRendering.IndirectDiffuse` | Light | What a white diffuse surface reflects of the indirect light, in nits |
| `DeferredRendering.LightingOnly` | Light | All the light that a white, rough, non-metal surface reflects |
| `Output.Depth` | Data | The distance to the nearest surface, black at `DepthViewFar` |
| `Output.Velocity` | Data | The motion of each pixel |
| `Output.BannerFont` | Light | The picture, with one line of the failure banner's font (Core's output) |
| `SkyOcclusion.Visibility` | Data | How much of the sky each surface sees, 0 where the volumes leave no sky's light |
| `ShadowMaps.SunVisibility` | Data | The part of the sun's or the moon's light that its map and its contact shadows leave |
| `ShadowMaps.Cascades` | Data | The sun's cascade of each surface, a hue for each, as Bevy's cascade view |
| `AmbientOcclusion.Raw` | Data | The visibility that XeGTAO gives each pixel |
| `AmbientOcclusion.BentNormal` | Data | XeGTAO's bent normal in the world |
| `ScreenSpaceReflections.Raw` | Light | The light that the screen-space reflections add at their hits, alone |

Each gem registers its own views. A view of an image of `SurfaceImages` gives a `SurfaceDebugView` (`DebugView.Surface`):
the number that the shading draws through the `DebugView` of its constants, so the renderer draws the view with no
knowledge of the gem. The screen-space reflections' pass draws its own view. A Data view shows as it is, after the
post effects; a Light view goes through the temporal gem and the post effects as the picture does.

To measure the light against a path tracer, use the reference views ([Debugging](DEBUGGING.md#reference-views)).
`screenshot --hdr` also saves the first view's picture after the temporal gem and before the post effects, in nits,
as a PFM: what the viewer sees, before the exposure and the tonemap.

## Change the renderer

- `Renderer` has one `Render` method for each step. Each method is its step, in order from top to bottom.
- `Models`, `Textures` and `Materials` read an asset when a frame first asks for it. `Instances` keeps a row for each
  mesh of each renderer, and writes again only the rows of what moved.
- `GpuPacker.Pack` in Core writes the row of a shader struct from its reflected fields. The renderer packs its
  material rows with it.
- A pass is one `RenderGraph.Compute` or `RenderGraph.Draw` call. The call names what the pass reads and writes.
- The graph puts the passes of a view into batches, and the GPU provider puts in one barrier call before each batch.
  A pass runs as early as its declared uses let it, also before a pass of an earlier stage. So declare each resource
  that a pass reads or writes, also a resource that its shader reads through a heap id in its constants. The graph
  declares the targets of a draw, the index buffer of an indexed draw, and the arguments and counts of an indirect
  draw or dispatch itself. In Debug builds it warns one time about a pass that dispatches or draws but declares no
  write.
- A step draws nothing until each shader entry point that it runs is built.
- Each frame, a step asks the GPU provider for its textures and buffers by name and description. The same name and
  description give the same resource. A resource that each view has of its own takes the view's index. A transient
  texture (`GetTransientTexture`) is the exception: it keeps nothing from the last frame, so the first use of it in
  each frame must write all of it.
- A C# struct that a shader reads is the twin of a Slang struct. Change both together ([Shader Standards](SHADER_STANDARDS.md)).
