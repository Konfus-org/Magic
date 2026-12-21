# Shaders

The shader library is the Slang code that each renderer and each game shader imports. Core has the part that each
renderer needs, and a rendering gem adds the modules of what it makes. The rules for shader code, and the form of a
file that is a port, are in [Shader Standards](SHADER_STANDARDS.md).

## Modules

The shader compiler loads a module and its imports from the assets. The name of a module starts with the root of its
asset directory. The engine adds the root, so no folder on disk holds it:

| Asset directory | Root | File | Import |
| --- | --- | --- | --- |
| Core's `Resources/` | `Magic` | `Shaders/Core/Heap.slang` | `import Magic.Core.Heap;` |
| A gem's `Resources/` | The gem's name | `Prepass.slang` | `import DeferredRendering.Prepass;` |
| The game's folder | The project's name | `Shaders/Water.slang` | `import Samples.Water;` |

- `import R.X.Y;` loads `R/Shaders/X/Y.slang` when that asset exists. Otherwise it loads `R/X/Y.slang`. A module in
  the `Shaders/` folder of a game thus adds to the library.
- A module is in the gem that makes what it describes, in the folder of its concept. A gem imports the modules of
  Core and of the gems that it references ([Rendering](RENDERING.md)).
- A module that holds the twin of a C# struct is in the folder that matches the folder of that struct.
- Call a helper of the library. Do not write its maths again in a module. Look in Core's `Core/Math` first.
- The shader of the failure banner and its font are in Core's assembly, so the banner builds when no shader file is
  found.

## Contracts

A material shader is a struct that implements the material contract, `IMaterial`. An effect implements one of the
three effect contracts of the post effects gem.

- The struct gives each param its default as the initializer of the field. A param that a `.mat` leaves out takes
  it, or 0 with no initializer.
- A material shader declares a trait as a constant of its struct. What each trait does to the picture is in
  [Materials](RENDERING.md#materials):
  - `static const uint Translucent = 1;` makes the material transmissive.
  - `static const uint Porous = 1;` makes the material porous. Each other material is solid.
- The material asset, not the shader, makes a surface masked or blended.

To add a material to a game:

1. Implement the contract in a module of the game.
2. Name the module in the asset that uses it.

To add a pixel effect, which changes the picture and fades in as the camera goes into a volume:

1. Write a struct that implements `IPixelEffect`, in a module with the name of the struct. Its fields are the params
   of the effect: numbers only. Its `Apply` returns the colour of a pixel after the effect.
2. Make a `.mat` that names the module and sets the params. Put it in a `PostProcessing`: on an entity with a
   `Volume` to hold inside it, or with no `Volume` to hold everywhere.

To add a point effect, which holds at each point inside a volume:

1. Write a struct that implements `IPointEffect`, in a module with the name of the struct. Its fields are the params
   of the effect: numbers only, 64 bytes at most.
2. Make a `.mat` that names the module and sets the params. Put it in a `PostProcessing` on an entity with a
   `Volume`.
3. In the shader that applies the effect, call `GetPointEffect` with the struct and the world point. Mix its `value`
   into the value that holds outside by its `weight`.
4. In the gem that applies the effect, give the rows of the effect for the view to the shader, and declare the read
   of the rows in the pass. `SkyOcclusionEffect` is the example to read.
