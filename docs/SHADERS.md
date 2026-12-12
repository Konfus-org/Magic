# Shaders

The shader library is the Slang code that each renderer and each game shader imports. It is in `src/Core/Resources/Shaders/`.
The rules for shader code are in [Shader Standards](SHADER_STANDARDS.md).

## Modules

A module is one file, and its path is its name. `Core/Math.slang` starts with `module "Core/Math";`. Another module
imports it with `import Core.Math;`.

The shader compiler loads a module and its imports from the assets. A module in the `Shaders/` folder of a game adds
to the library.

- `Core/` has what each module needs: the heap that each resource is read through (`Heap`), the data of a pass
  (`Pass`), math (`Math`), and the noise that more than one pass reads (`Noise`). Its third-party code has its
  licence in the `THIRD-PARTY-NOTICES.md` beside it.
- `Surface/` has the data that a material gets for a pixel, and the data that it gives back.
- `Material/` has the material contract, `IMaterial`, and the materials of each project: `Standard`, which is
  metal-roughness PBR, `Glass`, which is translucent, and `Foliage`, which is `Standard` for leaves and needles and is
  porous. The material asset, not the shader, makes a surface masked or blended
  ([Rendering](RENDERING.md#materials)).
- `Effect/` has the three effect contracts of a `PostProcessing` component. `IPointEffect`, with `GetPointEffect`,
  gives a shader the params of an effect at a point of the world. `IPixelEffect` is an effect that changes the
  picture of a view, pixel by pixel. `ICameraEffect` is an effect whose params hold at the camera of a view, for the
  gem that owns the effect to read (`CameraView.CameraEffects.TryGet`), such as the bloom's values.
- A material shader declares a trait as a constant of its struct, which the renderer reads by reflection:
  - `static const uint Translucent = 1;` draws it over the lit picture, letting what is behind through, as `Glass`.
  - `static const uint Porous = 1;` lets the sky's light through the gaps between its leaves, as `Foliage`: a sky
    occlusion gem fades the sky through it, from the solid surfaces under it to the top of what covers it. Every
    other material is solid, and what covers it hides the sky.

The tables and techniques of a renderer are in the `Resources/Shaders/` folder of its gem ([Rendering](RENDERING.md)).

## Contracts

A contract between shaders is an interface, named `I` and a noun. A pass that works with each implementation is
generic over the interface.

To add a material to a game:

1. Implement the contract in a module of the game.
2. Name the module in the asset that uses it.

To add a point effect, which holds at each point inside a `Volume`:

1. Write a struct that implements `IPointEffect`, in a module with the name of the struct. Its fields are the params
   of the effect: numbers only, 64 bytes at most.
2. Make a `.mat` that names the module and sets the params. Put it in the `PostProcessing` of an entity with a `Volume`.
3. In the shader that applies the effect, call `GetPointEffect` with the struct and the world point. Mix its `value`
   into the value that holds outside by its `weight`.
4. In the Volumes gem, find the rows of the effect for the view with `PointEffects.Find`, from the rows buffer that
   `PointEffects.Upload` returns, and give them to the shader in its constants. Declare a read of the rows' buffer in the pass. The shader writes the effect at each
   surface into an image of the gem that applies it, as `Volumes/Surfaces.slang` writes `AmbianceEffect` into
   Core's `SurfaceImages.AmbientLight`.

To add a pixel effect, which changes the picture and fades in as the camera goes into a `Volume`:

1. Write a struct that implements `IPixelEffect`, in a module with the name of the struct. Its fields are the params
   of the effect: numbers only. Its `Apply` returns the colour of a pixel after the effect.
2. Make a `.mat` that names the module and sets the params. Put it in a `PostProcessing`: beside a `Volume` to hold
   inside it, or alone to hold everywhere.

Nothing else is necessary. The renderer tells the kinds apart by the contract that the struct implements, and
the post effects gem runs each pixel effect in a pass of its own
([PostEffects](../src/Gems/Rendering/PostEffects/README.md#pixel-effects)).

## Post effects

The post effects, the sky and the temporal anti-aliasing are gems of their own, each with its shaders in its
`Resources/Shaders/` folder ([Rendering](RENDERING.md#the-gems)). They have no contract in the library.

Code from another engine keeps its licence, in the `THIRD-PARTY-NOTICES.md` beside it: the library's, or its gem's.
