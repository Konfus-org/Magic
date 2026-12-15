# Shaders

The shader library is the Slang code that each renderer and each game shader imports. Core's part is in
`src/Core/Resources/Shaders/`. A rendering gem adds the modules of what it makes, in its `Resources/Shaders/` folder.
The rules for shader code are in [Shader Standards](SHADER_STANDARDS.md).

## Modules

A module is one file, and its path is its name. `Core/Math.slang` starts with `module "Core/Math";`. Another module
imports it with `import Core.Math;`.

The shader compiler loads a module and its imports from the assets. A module in the `Shaders/` folder of a game adds
to the library.

- `Core/` has what each module needs: the heap that each resource is read through (`Heap`), the data of a pass
  (`Pass`), math (`Math`), the noise that more than one pass reads (`Noise`), the full-screen triangle and the last
  passes of a frame (`Output`), and the font of a failure's text (`Font`, which is in Core's assembly with the failure banner, not in the folder). Its third-party code has its licence in the
  `THIRD-PARTY-NOTICES.md` beside it.
- `Surface/` has the data that a material gets for a pixel and the data that it gives back (`Surface`), and the
  surface that a renderer lights, which is made from that data (`MaterialSurface`).
- `Material/` has the material contract, `IMaterial`. `Materials` writes the row of a material that sets no param,
  and `Failure` is the material of a mesh whose model, material or material shader failed. The materials of each
  project are in the `Material/` folder of DeferredRendering: `Standard`, which is metal-roughness PBR, `Glass`,
  which is translucent, and `Foliage`, which is `Standard` for leaves and needles and is porous. The material asset,
  not the shader, makes a surface masked or blended ([Rendering](RENDERING.md#materials)).
- `View/` has the view that a pass draws (`View`): `GpuView`, the twin of `GpuView.cs`, and its transforms.
- `World/` has the world on the GPU (`World`): the meshes, the instances and the rows of their materials.
- `Shading/` has the vertex stage of the passes that draw the world's meshes (`Mesh`).
- `DeferredRendering/`, in that gem, has what the gems that draw into the renderer share: the G-buffer, the
  transparency's layers, the lights of a view and their clusters (`Lights`), and the shading of a surface
  ([The shading modules](#the-shading-modules)).
- `GpuCulling/`, in that gem, has the rows that the culling reads from other gems (`MeshLods`, `CullView`).
- `Effect/` has the three effect contracts of a `PostProcessing` component. `IPointEffect`, with `GetPointEffect`,
  gives a shader the params of an effect at a point of the world. `IPixelEffect` is an
  effect that changes the picture of a view, pixel by pixel. `ICameraEffect` is an effect whose params hold at the
  camera of a view, for the gem that owns the effect to read (`CameraView.CameraEffects.TryGet`), such as the
  bloom's values. The three are in the PostProcessing gem.
- A material shader declares a trait as a constant of its struct, which the renderer reads by reflection:
  - `static const uint Translucent = 1;` draws it over the lit picture, letting what is behind through, as `Glass`.
  - `static const uint Porous = 1;` lets the sky's light through the gaps between its leaves, as `Foliage`: a sky
    occlusion gem fades the sky through it, from the solid surfaces under it to the top of what covers it. Every
    other material is solid, and what covers it hides the sky.

A module is in the folder of its concept. A module that holds the twin of a C# struct is in the folder that matches
the folder of that struct: `View/` for `Graphics/Views/`, `World/` for `Graphics/Worlds/`, and the folder of a gem
for a struct of that gem. The twins of the rows of an effect are the exception: they are in `Effect/`, with the
contract that reads them. A module is in the gem that makes what it describes. A gem imports the modules of Core and
of the gems that it references ([Rendering](RENDERING.md)).

### The shading modules

`Mesh` is in Core's `Shading/` folder, `MeshLods` and `CullView` are in `GpuCulling/`, and the others are in
`DeferredRendering/`.

| Module | What it has |
| --- | --- |
| `Mesh` | The vertex stage of the passes that draw surfaces |
| `Depth` | The pixel stage of a draw that writes only its depth |
| `GBuffer` | The targets of the prepass, `WritePrepass`, `ReadGBuffer` and `DecodeNormal` |
| `DepthNormal` | The world position and the normal of a surface from the depths |
| `Layers` | The transparency's layers, `LoadLayerPoint`, and `WriteSurfaceLayers` for a pass that writes a surface image |
| `PbrLighting`, `PbrFunctions` | The BRDF and the light of a standard surface |
| `Transmission` | The light that a transmissive surface lets through |
| `EnvironmentLight` | The light of the environment at a surface |
| `Occlusion` | The ambient occlusion that the shading reads |
| `LightVisibility` | The rule of the channels of the local lights' shadows |
| `SpecularAntiAliasing` | The roughness of a surface whose normal turns fast across a pixel |
| `Raymarch` | The ray march through the depths |
| `HalfSize` | The weights that bring a half-size texture to a pixel |
| `Failures` | What the shading draws over a surface whose asset failed |
| `MeshLods` | The levels of detail of each mesh, the twin of `GpuMeshLod.cs` |
| `CullView` | A view that a gem writes on the GPU for the culling, the twin of `GpuCullView.cs` |

### Where a helper is

Call the helper. Do not write its maths again in a module.

| Helper | Module | What it gives |
| --- | --- | --- |
| `DrawFullscreenVertex` | `Core/Output` | The vertex of a triangle that covers the view, with its UV |
| `GetLuminance` | `Core/Math` | The Rec. 709 luminance of a linear colour |
| `EncodeGamma`, `DecodeGamma` | `Core/Math` | A colour on the gamma curve of 2.2, and back |
| `DecodeSrgb` | `Core/Math` | The linear colour of an sRGB colour |
| `ToViewZ` | `Core/Math` | The view z of a reversed depth, from the near plane |
| `NormalizeSafe`, `GetOrthonormalBasis` | `Core/Math` | A unit vector that allows a length of zero, and a basis round a direction |
| `IsFontDot` | `Core/Font` | Whether the 5 by 7 font has a dot at a place of a character's cell |
| `DecodeNormal` | `DeferredRendering/GBuffer` | The world normal of the prepass's normal target |
| `get_world_position`, `get_depth_normal` | `DeferredRendering/DepthNormal` | The world position and the normal of a pixel from the depths |
| `WriteSurfaceLayers` | `DeferredRendering/Layers` | The write of each layer of a pixel of a surface image, through `ISurfaceWriter` |

## Contracts

A contract between shaders is an interface, named `I` and a noun. A pass that works with each implementation is
generic over the interface.

The struct of a material shader gives each param its default as the initializer of the field, such as
`public float intensity = 0.05;`. A param that a `.mat` leaves out takes it, or 0 with no initializer. The contracts
of the material shaders are `IDefaultInitializable` for that.

To add a material to a game:

1. Implement the contract in a module of the game.
2. Name the module in the asset that uses it.

To add a point effect, which holds at each point inside a volume:

1. Write a struct that implements `IPointEffect`, in a module with the name of the struct. Its fields are the params
   of the effect: numbers only, 64 bytes at most.
2. Make a `.mat` that names the module and sets the params. Put it in a `PostProcessing` with the shape of a
   volume (`"shape": "box"`).
3. In the shader that applies the effect, call `GetPointEffect` with the struct and the world point. Mix its `value`
   into the value that holds outside by its `weight`.
4. In the gem that applies the effect, find the rows of the effect for the view with
   `CameraView.PointEffects.Find`, and give them to the shader in its constants. Declare a read of
   `CameraView.PointEffects.Rows` in the pass. The shader writes the effect at each surface into an image of the gem
   that applies it, as `PostProcessing/Surfaces.slang` writes `AmbianceEffect` into the renderer's
   `SurfaceImages.AmbientLight`.

To add a pixel effect, which changes the picture and fades in as the camera goes into a volume:

1. Write a struct that implements `IPixelEffect`, in a module with the name of the struct. Its fields are the params
   of the effect: numbers only. Its `Apply` returns the colour of a pixel after the effect.
2. Make a `.mat` that names the module and sets the params. Put it in a `PostProcessing`: with the shape of a
   volume to hold inside it, or with no shape to hold everywhere.

Nothing else is necessary. The PostProcessing gem tells the kinds apart by the contract that the struct implements, and
runs each pixel effect in a pass of its own
([PostProcessing](../src/Gems/Rendering/PostProcessing/README.md#pixel-effects)).

## Post effects

The post effects, the sky and the temporal anti-aliasing are gems of their own, each with its shaders in its
`Resources/Shaders/` folder ([Rendering](RENDERING.md#the-gems)). They have no contract in the library.

Code from another engine keeps its licence, in the `THIRD-PARTY-NOTICES.md` beside it: the library's, or its gem's.
