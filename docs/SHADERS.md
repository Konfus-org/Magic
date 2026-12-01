# Shaders

The shader library is the Slang code that each renderer and each game shader imports. It is in `src/Resources/Shaders/`.
The rules for shader code are in [Shader Standards](SHADER_STANDARDS.md).

## Modules

A module is one file, and its path is its name. `Core/Math.slang` starts with `module "Core/Math";`. Another module
imports it with `import Core.Math;`.

The shader compiler loads a module and its imports from the assets. A module in the `Shaders/` folder of a game adds
to the library.

- `Core/` has what each module needs: the heap that each resource is read through (`Heap`), the data of a pass
  (`Pass`), and math (`Math`).
- `Surface/` has the data that a material gets for a pixel, and the data that it gives back.
- `Material/` has the material contract, `IMaterial`, and the materials of each project: `Standard`, which is
  metal-roughness PBR, `Glass`, which is translucent, and `Foliage`, which is `Standard` for leaves and needles and is
  porous. The material asset, not the shader, makes a surface masked or blended
  ([Rendering](RENDERING.md#materials)).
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

## Post effects

The post effects, the sky and the temporal anti-aliasing are gems of their own, each with its shaders in its
`Resources/Shaders/` folder ([Rendering](RENDERING.md#the-gems)). They have no contract in the library.

Code from another engine keeps its licence, in the `THIRD-PARTY-NOTICES.md` beside it: the library's, or its gem's.
