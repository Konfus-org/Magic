# Shader Standards

The rules for Slang shaders in Magic. [Code Standards](CODE_STANDARDS.md) covers the C# that shares their structs.

- Slang 2026, warnings as errors. One module in each file, named by its root and its path
  ([Shaders](SHADERS.md#modules)): Core's `Shaders/Core/Heap.slang` starts with `module "Magic/Core/Heap";`, and
  another module imports it with `import Magic.Core.Heap;`.
- Read every resource through the heap's references in `Core/Heap.slang`. Never declare one. The failure banner is
  the exception: it declares its own heap binding, so that it builds when another module does not.
- Name a pass for its job, a verb and what it acts on (`ResolveLayers`, `CopyFarTiles`), in its feature's module. Its
  constants are one struct, which the entry reads with `LoadConstants<T>()` after `GetPassHeader()`.
- Names follow [Naming](CODE_STANDARDS.md#naming):
  - A function that returns a value starts with `Get` (`GetLuminance`), or `Load`/`Sample` for memory reads, `To` for
    conversions, `Encode`/`Decode` for packing and `Create` for a struct it builds. A contract's work is `Evaluate`,
    `Shade` or `Apply`.
  - A bool starts with `Is`, `Has` or `Can` (`IsCutOut`).
  - A function of Magic is in PascalCase. A function of a port keeps the name of its source
    (`position_world_to_clip`), and so can a helper that Magic adds to the port's module.
  - A field is in snake_case (`is_proxy`). A param of a material or an effect is in camel case, as its file names it
    (`baseColor`).
  - A contract is `I` plus a noun (`IMaterial`), and what it gets is the noun plus `Inputs` (`SurfaceInputs`). A heap
    reference ends in `Ref`, stage-to-stage data in `Varyings`, a draw's outputs in `Targets`. A set of codes is an
    `enum`.
  - A struct shared with C# has the same type name as its C# twin: `<Pass>Constants` for the constants of a pass
    (`SetupCascadesConstants`), and `Gpu<Thing>` for a row of a buffer (`GpuLight`). Constants that several passes share
    are named for what those passes do together (`ShadingConstants`). A struct of a port can keep the name of its source
    (`CacaoConstants`), and the struct of a material or an effect has the name of its file (`BloomEffect`): the C# twin
    then takes that name.
- Put what a struct does on it as extensions (`view.position_world_to_clip(position)`), so a struct shared with C# keeps
  only its fields. Return a struct rather than `out` parameters.
- A struct C# reads or writes holds only 32-bit scalars, their vectors, row-major matrices, heap references and such
  structs. Its C# twin is sequential with `Pack = 4` and names the Slang struct and its module in its summary. It can
  hold a heap reference as its handle (`GpuTexture`, `GpuSampler`). Nothing checks that the two match, so change them
  together.
- A contract between shaders is an interface, and a pass that works with any implementation is generic over it.
- Totals across a dispatch run in a one-thread pass after it (`ComputeAverage`).
- Use wave intrinsics only where the result can't depend on wave size (32 or 64) or the order is already arbitrary. No
  16-bit types, and no runtime-indexed resource arrays but the heap's.
  - Slang's `f16tof32` and `f32tof16` emit 16-bit types (the Int16 and Float16 capabilities) in SPIR-V. Pack a float
    into 16 bits with 32-bit bit math, as `PackTop16` and `UnpackTop16` in `DeferredRendering/Transparency.slang` do.
- Index an array that a struct holds by value only with a constant: unroll the loop, or pick the item with a helper
  that does (`GetCascadeMap` in `CascadedShadows/Cascades.slang`). An index that is known only as the shader runs
  makes the compiler keep the whole array in memory for each pixel. A table in a buffer (`ArrayRef`) takes any index.
- Guard values where they go wrong: clamp roughness where the BRDF takes it, keep n·v above 0, normalise with the
  helper that allows zero, and use `SampleGrad` or `SampleLevel` inside a branch.
- A compute pass has no implicit derivatives. Code it may run takes them as inputs, as `SurfaceInputs` does.
- Few variants: a generic for what changes the pipeline, a `[branch]` on a draw-wide value for the rest.
- The material contract lives once, in Core's part of the shader library (`src/Core/Resources/Shaders/Material/`).
  The shading models and the materials are in the gem of the renderer
  (`src/Gems/Rendering/DeferredRendering/Resources/`), with its own tables and techniques.
- The first comment of a ported file names the source, its version and its licence, and lists each change from the
  source under "Changes from the source". The `THIRD-PARTY-NOTICES.md` of the gem, or the one beside the file in
  Core's part of the library, lists the source. Which sources a port can have, and what it keeps of its source, is
  rule 6 of the [rendering skill](../tools/Agents/skills/rendering/SKILL.md).
